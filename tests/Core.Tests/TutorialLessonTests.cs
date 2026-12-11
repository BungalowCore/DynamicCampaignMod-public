using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// ((Tutorial lessons, as built) The Black Sea tutorial's lessons 1 to 6 as the mod
// ships them: they start with a new game and with an older held save; every tick and lesson on built states, fed by the state alone and by the
// UI's notes; the lock's keys cumulative, its refused line, nothing locked without lessons or after Free play; the scripted pair placed in
// open sea where Alpha does not meet it herself and the search plane finds it with her in reach, left alone by the held enemy and sent home after
// lesson 6; the lost search plane's report, an avoided contact; no red aircraft in the air; a front his landing opens held until Free play; no
// Admiralty offers meanwhile; a save and load in the middle of each lesson.
internal static class TutorialLessonTests
{
    private const string Tutorial = "black_sea_1985_tutorial", Red = "red", Blue = "blue";

    private static CampaignSim Start(IUnitCatalog own = null)
    {
        CampaignDefinition definition = GameMasterWorlds.Def(Tutorial);
        definition.fogOfWar = true;
        IUnitCatalog catalog = own ?? RatingsTests.CatalogOf(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { PlayerSideId = Blue, NewRules = true }), GameMasterWorlds.Nav(Tutorial), catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static LessonDefinition Step(CampaignSim sim, string id) => sim.State.Definition.lessons.Step(id);

    private static GeoPoint MarkOf(CampaignSim sim, string id) => new GeoPoint(Step(sim, id).mark.lat, Step(sim, id).mark.lon);

    private static GeoPoint ContactPoint(CampaignSim sim) => new GeoPoint(sim.State.Definition.lessons.contact.lat, sim.State.Definition.lessons.contact.lon);

    private static TaskForce Alpha(CampaignSim sim) => sim.State.TaskForces.First(t => t.Id == Lessons.IdOf(sim.State, "alpha"));

    private static Squadron Orions(CampaignSim sim) => sim.State.Squadron(Lessons.IdOf(sim.State, "vp11"));

    private static int StepOf(CampaignSim sim) => sim.State.Lesson.Step;

    // A contact fought as the long run fights it (the preset deployment, auto-resolved); the lessons checked first, as the UI's tick sees it.
    private static void Fight(CampaignSim sim, List<BattlePlan> plans)
    {
        Lessons.Check(sim);
        if (sim.State.PendingEngagement is Engagement contact)
        {
            Deployment deployment = ContactDefaults.Preset(sim, contact);
            if (!ContactDefaults.Empty(deployment))
            {
                BattlePlan plan = ContactDefaults.Plan(sim, contact, deployment);
                plans.Add(plan);
                ContactDefaults.Apply(sim, plan, ContactDefaults.Fight(sim, plan, ContactDefaults.Seed(contact)));
            }
            sim.State.PendingEngagement = null;
        }
        if (sim.State.WarWill.Offer != null)
            WarEnding.FightOn(sim.State);
        sim.State.PendingMerge = null;
        sim.Held = false;
    }

    // The clock on in 10-minute steps until `done` (or `hours`), the lessons checked at each step as the UI's tick does; contacts left pending.
    private static bool RunUntil(CampaignSim sim, Func<bool> done, double hours, Action each = null)
    {
        DateTime end = sim.State.Now.AddHours(hours);
        while (sim.State.Now < end)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            Lessons.Check(sim);
            each?.Invoke();
            if (done())
                return true;
            if (sim.State.PendingEngagement != null)
                return false;
            sim.State.PendingMerge = null;
            sim.Held = false;
        }
        return done();
    }

    // Lessons 1 to 3 done as the player does them: the SITREP read, the clock run, a speed picked and a pause, Alpha's Sortie.
    private static void ThroughLessonThree(CampaignSim sim)
    {
        CampaignState state = sim.State;
        Lessons.Note(state, Lessons.SitrepClosed);
        Lessons.Check(state, sim.Catalog);
        state.Now = state.Now.AddMinutes(10);
        Lessons.Note(state, Lessons.SpeedPicked);
        Lessons.Note(state, Lessons.ClockPaused);
        Lessons.Check(state, sim.Catalog);
        TaskForce alpha = Alpha(sim);
        sim.Orders.Sortie(alpha);
        alpha.LeavingPortUntil = default;
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 4, $"(through lesson 3: at {StepOf(sim)})");
    }

    // Lesson 4 done: Alpha's course into the ring and the clock run until she is there; lesson 5 begins, the pair placed.
    private static void ThroughLessonFour(CampaignSim sim)
    {
        ThroughLessonThree(sim);
        TaskForce alpha = Alpha(sim);
        string refused = sim.Missions.Course(alpha, MarkOf(sim, "orders"), append: false);
        Assert.True(refused == null, $"(Alpha's course into the ring: {refused})");
        Assert.True(RunUntil(sim, () => StepOf(sim) == 5, 24), $"(Alpha in the ring: at {GeoPoint.DistanceNm(alpha.Position, MarkOf(sim, "orders")):0} nm, lesson {StepOf(sim)})");
    }

    // A P-3C armed in the AntiShip loadout and launched from Sinop Airfield (AIR OPS' LAUNCH).
    private static PendingFlight LaunchOrion(CampaignSim sim)
    {
        LoadoutSpec loadout = sim.Catalog.Aircraft("usn_p-3c").Loadouts.FirstOrDefault(l => l.Name == "AntiShip")
                              ?? sim.Catalog.Aircraft("usn_p-3c").Loadouts.First(l => l.Weapons.Any(w => w.Value > 0));
        PendingFlight pending = sim.Air.Prepare(Orions(sim), "usn_p-3c", loadout.Name, 1, "Pelican 1", launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"(the P-3C armed: {refused})");
        return pending;
    }

    // --- The start, the data -------------------------------------------------------------------------------------------------------------------

    // A new tutorial game starts at lesson 1 of the data's six, the units named found; the data reads clean; East Asia has no lessons.
    public static void TheLessonsStartWithANewTutorialGame()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Assert.True(state.Definition.lessons.Problem(state.Definition) == null, "the data reads clean");
        // ((Lessons 7 to 10) Counted from the data.) ((Lessons 11 to 14) The fourteen, in their order.)
        Assert.True(state.Lesson != null && Lessons.Running(state) && StepOf(sim) == 1 && Lessons.Count(state) == state.Definition.lessons.steps.Count && Lessons.Count(state) == 14,
                    $"lesson 1 of {Lessons.Count(state)}");
        Assert.True(string.Join(", ", state.Definition.lessons.steps.Select(s => s.title)) == "The map, Time, Your ships, Orders at sea, Search, First battle, Special forces, Intelligence, "
                    + "Air strike, The landing, Supply, The land war, The yard, Your war", "the fourteen titles in their order");
        Assert.True(state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "bravo")).Name == "Surface Group Bravo", "Surface Group Bravo found by id");
        Assert.True(Lessons.IdOf(state, "alpha") != 0 && Alpha(sim).Name == "Surface Group Alpha" && Orions(sim)?.Name == "VP-11 Detachment", "Alpha and VP-11 found by id");
        Assert.True(state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "east")).Name == "Submarine Patrol East"
                    && state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "charlie")).Name == "Landing Group Charlie"
                    && state.Squadron(Lessons.IdOf(state, "vmfa314"))?.Name == "VMFA-314", "Submarine Patrol East, Charlie and VMFA-314 found by id");
        LessonCard card = Lessons.Card(state);
        Assert.True(card.Header == $"LESSON 1 OF {Lessons.Count(state)}" && card.Name == "First Command" && card.Title == "The map" && card.Tasks.Count == 2 && card.Bases.SequenceEqual(new[] { "istanbul", "sinop" }),
                    $"the card: {card.Header}, {card.Title}");
        foreach (LessonDefinition lesson in state.Definition.lessons.steps)
            Assert.True(!string.IsNullOrWhiteSpace(lesson.text) && !string.IsNullOrWhiteSpace(lesson.@short) && lesson.tasks.All(t => LessonsDefinition.KnownDone(t.done)), $"lesson {lesson.id}'s card whole");
        Assert.True(Step(sim, "battle").battleControls.Count == 4, "lesson 6: four lines on the battle's controls");
        CampaignSim east = GameMasterWorlds.Start("east_asia_1985", Blue);
        Assert.True(east.State.Lesson == null && !Lessons.Running(east.State) && Lessons.Allows(east.State, "clock") && Lessons.Card(east.State) == null, "East Asia: no lessons");
    }

    // ((Today's geometry) Lesson 4's point and the pair's are open sea; the pair 100 to 200 nm from every point of lesson 4's ring and beyond the
    // contact range of the waters between them (Alpha does not meet it herself), inside lesson 5's search ring, and within Alpha's join range of
    // a contact opened at the pair.
    public static void TheContactsPlaceFitsTheRules()
    {
        CampaignSim sim = Start();
        NavGrid nav = sim.Nav;
        GeoPoint ring = MarkOf(sim, "orders"), pair = ContactPoint(sim), search = MarkOf(sim, "search");
        double ringNm = Step(sim, "orders").mark.nm;
        Assert.True(nav.IsOpenWater(ring, NavGrid.OpenWaterDepthM) && nav.IsOpenWater(pair, NavGrid.OpenWaterDepthM), "both points in open water");
        Assert.True(nav.CoastDistanceNm(pair) >= Battles.OpenSeaNm, $"the pair in open sea ({nav.CoastDistanceNm(pair):0} nm off the coast)");
        Assert.True(nav.FindPath(sim.State.Position(sim.State.Base("istanbul")), ring) != null, "lesson 4's ring reached from Istanbul through the Bosporus");
        foreach (int bearing in Enumerable.Range(0, 12).Select(i => i * 30))
        {
            GeoPoint alpha = GeoPoint.Offset(ring, bearing, ringNm);
            double apart = GeoPoint.DistanceNm(alpha, pair);
            Assert.InRange(apart, 100, 200, $"the pair from Alpha at the ring's edge ({bearing}°)");
            ContactRanges waters = Battles.RangesAt(nav, GeoPoint.Midpoint(alpha, pair));
            Assert.True(apart > waters.ContactNm, $"Alpha at {bearing}° makes no contact herself: {apart:0} nm against {waters.ContactNm:0}");
            Assert.True(apart <= Battles.RangesAt(nav, pair).SurfaceJoinNm, $"Alpha at {bearing}° in reach of a contact at the pair: {apart:0} nm");
        }
        Assert.True(GeoPoint.DistanceNm(pair, search) <= Step(sim, "search").mark.nm, "the pair inside the search ring");
    }

    // --- The lock -----------------------------------------------------------------------------------------------------------------------------

    // Each lesson opens its keys and keeps the earlier ones; fast-forward is locked through all of them; a refused key names its lesson and the
    // task; the never-locked keys pass; on the last page everything the lessons open is open; after Free play nothing is locked.
    public static void TheLockOpensLessonByLessonAndKeepsWhatItOpened()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        int alpha = Lessons.IdOf(state, "alpha"), orions = Lessons.IdOf(state, "vp11"), hornets = Lessons.IdOf(state, "vmfa314"), east = Lessons.IdOf(state, "east"),
            bravo = Lessons.IdOf(state, "bravo");
        int charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie").Id;
        var flight = new Flight { Id = state.NextId(), Name = "Pelican 1", SideId = Blue, SquadronId = orions, UnitIni = "usn_p-3c", Position = sim.State.Position(state.Base("sinop_field")) };
        state.Flights.Add(flight);
        var keys = new (string Key, int Opens)[]
        {
            // (WEATHER and the map tools flyout from lesson 1.)
            ("bar.weather", 1), ("panel.tools", 1),
            ("clock", 2), ($"sortie:{alpha}", 3), ($"group:{alpha}", 4), ("order:course", 4), ("map.waypoint", 4),
            ("airops:sinop_field", 5), ($"launch:{orions}", 5), ($"ready:{orions}", 5), ("loadout:usn_p-3c:AntiShip", 5), ("bar.mission", 5), ("order:search", 5), ("order:search:40", 5),
            ($"group:{flight.Id}", 5), ("order:keep", 5),
            // ((Lessons 7 to 10) Their keys, each from its lesson on.)
            ("panel.admiralty", 7), ($"sortie:{east}", 7), ($"group:{east}", 7), ("panel.intel", 8),
            ($"launch:{hornets}", 9), ("loadout:usn_fa-18a:Strike", 9), ($"squadron:{hornets}", 9), ("order:strike:varna", 9),
            ($"sortie:{charlie}", 10), ($"group:{charlie}", 10), ("order:invade:varna", 10), ($"order:coverlanding:{charlie}", 10),
            // ((Lessons 11 to 14) Logistics, Bravo and Cover a lane; Fronts and VMFA-314's FRONT SUPPORT; the Shipyard and its Ships tab's ORDER; Victory.)
            ("panel.convoys", 11), ($"sortie:{bravo}", 11), ($"group:{bravo}", 11), ("order:coverlane", 11), ("order:coverlane:blue/istanbul>sinop#1", 11),
            ("panel.fronts", 12), ($"frontsupport:{hornets}", 12), ("panel.shipyard", 13), ("yard.order:ships", 13), ("panel.victory", 14),
        };
        // (What the lessons never open: fast-forward, the other loadouts and bases, AIR OPS' other buttons for VMFA-314, a flight's own course,
        // RTB and Land at, the Admiralty's command tabs and planning, Logistics' escort level, Buy tonnage and airlifts, the bases' own orders (the
        // sliders, priority, supply source), the Shipyard's Aircraft and Amphibious ORDER, refits and defences.)
        string[] shut =
        {
            "clock.fastforward", "loadout:usn_fa-18a:AntiShip", "loadout:usn_fa-18a:AirToAir", "loadout:usn_p-3c:Strike", "order:invade:odessa", "order:invade",
            "order:strike:odessa", "order:strikerail", "airops:yesilkoy", $"ready:{hornets}", $"alert:{hornets}", $"rebase:{hornets}", $"alert:{orions}",
            "order:fly", "order:rtb", "order:landat", "order:landbeach", "admiralty.command", "admiralty.plan", "yard.order",
            "logistics.escort", "logistics.tonnage", "logistics.airlift", "base.orders:sinop", "base.orders:istanbul", "yard.order:aircraft", "yard.order:amphibious", "yard.refit", "yard.defence",
            "panel.economy", "panel.fleet",
            // (The Formation Manager shut until Free play.)
            "bar.forces",
        };
        // ((Options, Guide, Encyclopedia and Messages open for all 14 lessons) Never locked: among NeverLocked, walked below.)
        Assert.True(new[] { "panel.options", "panel.guide", "panel.encyclopedia", "panel.messages" }.All(Lessons.NeverLocked.Contains), "the four windows never locked");
        int last = Lessons.Count(state) + 1;
        // (Lessons 1 to 14 and the last page; a key a later lesson opens is left out of the shut ones.)
        foreach (int step in Enumerable.Range(1, 14).Append(last))
        {
            state.Lesson.Step = step;
            foreach (var (key, opens) in keys)
                Assert.True(Lessons.Allows(state, key) == (step >= opens), $"lesson {step}: {key} {(step >= opens ? "open" : "locked")}");
            foreach (string locked in shut.Where(k => !Lessons.Data(state).steps.Any(s => s.opens.Contains(k))))
                Assert.True(!Lessons.Allows(state, locked), $"lesson {step}: {locked} locked");
            foreach (string free in Lessons.NeverLocked)
                Assert.True(Lessons.Allows(state, free), $"lesson {step}: {free} never locked");
        }
        state.Lesson.Step = 4;
        string line = Lessons.Refused(state, "airops:yesilkoy");
        Assert.True(line == "AIR OPS at Yeşilköy opens when the lessons end. Now: sail Surface Group Alpha into the orange ring.", $"a key no lesson opens: {line}");
        // (A window by its name with its article; a line of the lessons known for the LESSON strip.)
        line = Lessons.Refused(state, "panel.shipyard");
        Assert.True(line == "The Shipyard opens in lesson 13, The yard. Now: sail Surface Group Alpha into the orange ring." && Lessons.IsRefusal(state, line)
                    && !Lessons.IsRefusal(state, "Outside your command: Surface Group Bravo is under CTF 60. You can look, not give orders."), $"the Shipyard: {line}");
        state.Lesson.Step = 1;
        line = Lessons.Refused(state, "clock");
        Assert.True(line == "The clock opens in lesson 2, Time. Now: read the situation report and press UNDERSTOOD.", $"the refused line: {line}");
        Assert.True(Lessons.Refused(state, "panel.shipyard", "The Shipyard").StartsWith("The Shipyard opens in lesson 13, The yard."), "the caller's name for it");
        // ((Lessons 11 to 14) Their lines: Logistics' shut parts and the Shipyard's other tabs by name.)
        Assert.True(Lessons.Refused(state, "logistics.escort").StartsWith("A lane's escort level opens when the lessons end.") && Lessons.Refused(state, "logistics.tonnage").StartsWith("Buying tonnage opens")
                    && Lessons.Refused(state, "logistics.airlift").StartsWith("An airlift opens") && Lessons.Refused(state, "yard.order:aircraft").StartsWith("Ordering aircraft opens when the lessons end.")
                    && Lessons.Refused(state, "yard.order:amphibious").StartsWith("Ordering assault ships opens") && Lessons.Refused(state, "yard.order:ships").StartsWith("Ordering ships opens in lesson 13, The yard."),
                    Lessons.Refused(state, "yard.order:ships"));
        Assert.True(Lessons.OpensIn(state, "order:search:40") == "Opens in lesson 5, Search." && Lessons.OpensIn(state, "sitrep") == null, "a grey order entry's line");
        Assert.True(Lessons.RefusedMover(state, Alpha(sim)).StartsWith("Orders to Surface Group Alpha open in lesson 4, Orders at sea."), "orders to Alpha before lesson 4");
        state.Lesson.Step = last;
        Assert.True(Lessons.OnLastPage(state) && Lessons.Card(state).LastPage && Lessons.Card(state).Button == "Free play" && Lessons.Task(state) == "press Free play on the lesson card",
                    "the last page: Free play");
        // ((Lessons 7 to 10) Their lines: a key with its article and plural, AIR OPS' buttons by their names.)
        state.Lesson.Step = 9;
        Assert.True(Lessons.Refused(state, "admiralty.command").StartsWith("The Admiralty's Command and Commanders tabs open when the lessons end. Now: launch four F/A-18As")
                    && Lessons.Refused(state, $"rebase:{hornets}").StartsWith("REBASE for VMFA-314 opens when the lessons end.")
                    && Lessons.Refused(state, "loadout:usn_fa-18a:AntiShip").StartsWith("The AntiShip loadout opens when the lessons end."), Lessons.Refused(state, "admiralty.command"));
        Lessons.Finish(state, sim.Fronts);
        Assert.True(!Lessons.Running(state) && keys.All(k => Lessons.Allows(state, k.Key)) && Lessons.Allows(state, "clock.fastforward") && Lessons.Refused(state, "panel.shipyard") == null,
                    "after Free play nothing is locked");
    }

    // Without a lesson state (another campaign, a save from before the hold) or after Free play: nothing locked, nothing grounded, his own front
    // not held, offers made as ever; Check and Note change nothing.
    public static void NothingChangesWithoutLessons()
    {
        CampaignSim east = GameMasterWorlds.Start("east_asia_1985", Blue);
        Assert.True(!Lessons.Check(east.State, east.Catalog) && !Lessons.Note(east.State, Lessons.SitrepClosed) && !Lessons.Grounds(east.State, Red)
                    && Lessons.Allows(east.State, "clock.fastforward") && east.State.Lesson == null, "East Asia: no lessons, nothing locked or grounded");
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        LandFrontState thrace = state.Fronts.Front("thrace");
        thrace.Opener = Blue;
        Assert.True(Lessons.Grounds(state, Red) && !Lessons.Grounds(state, Blue) && Hold.HoldsFront(state, thrace), "(lessons running: red grounded, his front held)");
        state.Lesson = null;
        Assert.True(!Lessons.Running(state) && !Lessons.Grounds(state, Red) && !Hold.HoldsFront(state, thrace) && Lessons.Allows(state, "clock"), "no lesson state: none of it");
        Assert.True(!Lessons.Check(state, sim.Catalog) && !Lessons.Note(state, Lessons.SpeedPicked) && state.Lesson == null, "and nothing noted");
        CampaignSim done = Start();
        Lessons.Finish(done.State, done.Fronts);
        Assert.True(!Lessons.Running(done.State) && !Lessons.Grounds(done.State, Red) && done.State.Hold == EnemyHold.Lifted && !Lessons.Check(done.State, done.Catalog),
                    "after Free play: lifted, nothing grounded, nothing checked");
    }

    // --- Lessons 1 to 3 ------------------------------------------------------------------------------------------------------------------------

    // Lesson 1 waits for the SITREP (the map's tick, a note only, filled by it); lesson 2 needs the clock run, then a speed, then a pause after
    // it (a pause before the speed is forgotten when the speed is picked); lesson 3 ends with Alpha at sea, the "open Istanbul" tick filled by it.
    public static void LessonsOneToThreeTickFromTheStateAndTheNotes()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Assert.True(!Lessons.Check(state, sim.Catalog) && StepOf(sim) == 1, "lesson 1 waits");
        Lessons.Note(state, Lessons.MapMoved);
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }) && StepOf(sim) == 1, "the map moved: its tick, still lesson 1");
        Lessons.Note(state, Lessons.SitrepClosed);
        Assert.True(Lessons.Check(state, sim.Catalog) && StepOf(sim) == 2 && state.Lesson.Ticked.Count == 0 && state.Lesson.StepStartedAt == state.Now, "the SITREP read: lesson 2");
        Assert.True(!Lessons.Note(state, Lessons.ClockPaused), "lesson 2: a pause before the clock has run counts for nothing");
        state.Now = state.Now.AddMinutes(10);
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), "the clock has run: tick 1");
        Lessons.Note(state, Lessons.ClockPaused);
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.Count == 1 && StepOf(sim) == 2, "a pause before a speed picked: not the last tick");
        Lessons.Note(state, Lessons.SpeedPicked);
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.Count == 2 && StepOf(sim) == 2, "a speed picked (it forgets the pause): tick 2");
        Lessons.Note(state, Lessons.ClockPaused);
        Assert.True(Lessons.Check(state, sim.Catalog) && StepOf(sim) == 3, "paused again: lesson 3");
        Assert.True(Lessons.Card(state).Title == "Your ships" && Lessons.Card(state).Header == $"LESSON 3 OF {Lessons.Count(state)}", "lesson 3's card");
        TaskForce alpha = Alpha(sim);
        Assert.True(!Lessons.Check(state, sim.Catalog) && StepOf(sim) == 3, "Alpha in port: lesson 3 waits");
        alpha.Name = "Renamed by the player";
        sim.Orders.Sortie(alpha);
        Assert.True(Lessons.Check(state, sim.Catalog) && StepOf(sim) == 4, "Alpha at sea (renamed, found by her id): lesson 4");
        Assert.True(state.Lesson.Endings.Count == 0 && state.Lesson.LastLesson == "ships", "no ending of note so far");
    }

    // (Lesson 2 at the UI's tick (NoteClock): run, a pause before any speed, then + pressed while still paused: the ticks
    // that follow, still paused, do not count the old pause; the clock run and paused again ends the lesson.
    public static void ASpeedPickedWhilePausedWaitsForANewPause()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Lessons.Note(state, Lessons.SitrepClosed);
        Lessons.Check(state, sim.Catalog);
        bool ran = false;
        Lessons.NoteClock(state, paused: false, ref ran);
        state.Now = state.Now.AddMinutes(10);
        Assert.True(!Lessons.NoteClock(state, paused: true, ref ran), "run, then paused with no speed picked: not counted");
        Lessons.Note(state, Lessons.SpeedPicked);
        for (int tick = 0; tick < 4; tick++)
        {
            Assert.True(!Lessons.NoteClock(state, paused: true, ref ran), $"+ pressed while paused: tick {tick} still paused, no new pause");
            Lessons.Check(state, sim.Catalog);
        }
        Assert.True(StepOf(sim) == 2, "still lesson 2");
        Lessons.NoteClock(state, paused: false, ref ran);
        Assert.True(Lessons.NoteClock(state, paused: true, ref ran) && Lessons.Check(state, sim.Catalog) && StepOf(sim) == 3, "run and paused again: lesson 3");
    }

    // --- Lessons 4 to 6 ------------------------------------------------------------------------------------------------------------------------

    // Lesson 4: the course into the ring ticks before she arrives; arriving ends it; lesson 5 places the pair at the data's point, two Tarantuls
    // of the side's, at sea with no order; lesson 5's ticks: the P-3C launched, its search in the ring, the pair found (here by the P-3C's
    // contact, Alpha in it); lesson 6: the contact, then settled (auto-resolved: "fought"), the pair sent home; then the last page. No red aircraft
    // in the air at any step.
    public static void LessonsFourToSixRunWithTheSearchPlaneAndAlpha()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        ThroughLessonThree(sim);
        TaskForce alpha = Alpha(sim);
        Assert.True(sim.Missions.Course(alpha, MarkOf(sim, "orders"), append: false) == null, "(the course)");
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }) && StepOf(sim) == 4, $"the course into the ring ticks, and the selection before it: {string.Join(",", state.Lesson.Ticked)}");
        var redAloft = new List<string>();
        void NoRedAircraft()
        {
            if (state.Flights.Any(f => f.SideId == Red) || state.PendingFlights.Any(p => state.Squadron(p.SquadronId)?.SideId == Red))
                redAloft.Add($"{state.Now:dd HH:mm}");
        }
        Assert.True(RunUntil(sim, () => StepOf(sim) == 5, 24, NoRedAircraft), $"Alpha arrives: lesson 5 ({GeoPoint.DistanceNm(alpha.Position, MarkOf(sim, "orders")):0} nm off)");
        TaskForce pair = Lessons.Pair(state);
        Assert.True(pair != null && pair.SideId == Red && pair.AtSea && pair.Ships.Count == 2 && pair.Ships.All(s => s.UnitIni == "wp_ptg_tarantul")
                    && GeoPoint.DistanceNm(pair.Position, ContactPoint(sim)) < 0.1 && pair.Route.Count == 0, "the pair placed at the data's point");
        double apart = GeoPoint.DistanceNm(alpha.Position, pair.Position);
        Assert.InRange(apart, 100, 200, "the pair from Alpha");
        PendingFlight pending = LaunchOrion(sim);
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), "launched: tick 1");
        Assert.True(RunUntil(sim, () => state.Flights.Any(f => f.SquadronId == Orions(sim).Id), 6, NoRedAircraft), "(the P-3C airborne)");
        Flight orion = state.Flights.First(f => f.SquadronId == Orions(sim).Id);
        string refused = sim.Missions.Search(orion, MarkOf(sim, "search"), Missions.AreaNm);
        Assert.True(refused == null, $"(the search ordered: {refused})");
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }), "searching inside the ring: tick 2");
        bool met = RunUntil(sim, () => state.PendingEngagement != null || StepOf(sim) == 6, 12, NoRedAircraft);
        Assert.True(met && StepOf(sim) >= 5, $"the pair found ({state.Lesson.Step})");
        Lessons.Check(state, sim.Catalog);
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 6, $"lesson 6 ({StepOf(sim)})");
        if (state.PendingEngagement == null)
            Assert.True(RunUntil(sim, () => state.PendingEngagement != null, 12, NoRedAircraft), "(the contact opens)");
        Engagement contact = state.PendingEngagement;
        Assert.True(state.Lesson.EngagementId == contact.Id && contact.Contacts.Any(m => m.Id == pair.Id), "the pair's contact kept");
        // ((1.0.4 contact rings, S4: his task forces farther out are on the contact screen's "Can join" list, unticked; only a ticked one
        // joins) Alpha, out in the contact's can-join area, is on the list; ticked, as the lesson's player would, it joins.)
        Assert.True(sim.Battles.InReach(contact, Blue).Contains(alpha) || contact.Contacts.Contains(alpha) || sim.Battles.CanJoin(contact).Any(x => x.Mover == alpha),
                    $"Alpha in reach of the fight or on its can-join list ({GeoPoint.DistanceNm(alpha.Position, contact.Point):0} nm)");
        if (!sim.Battles.InReach(contact, Blue).Contains(alpha))
            Assert.True(sim.Battles.Tick(contact, alpha.Id, true) && sim.Battles.InReach(contact, Blue).Contains(alpha), "(Alpha ticked to bring)");
        Assert.True(sim.Battles.InReach(contact, Red).All(m => m is not Flight), "no red flight joins");
        Lessons.Check(state, sim.Catalog);
        Assert.True(state.Lesson.Ticked.Contains(0) && !state.Lesson.Ticked.Contains(2), "the contact: tick 1, not settled");
        Lessons.Note(state, Lessons.DeployPressed);
        var plans = new List<BattlePlan>();
        Fight(sim, plans);
        Assert.True(plans.Count == 1 && !plans[0].Units.Any(u => u.SideId == Red && (u.FieldSortie || u.Kind == BattleUnitKind.Aircraft)), "fought, no red aircraft in it");
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 7 && Lessons.Card(state).Title == "Special forces" && state.Lesson.Endings["battle"] == "fought", $"settled: lesson 7 ({StepOf(sim)}, {state.Lesson.LastEnding})");
        Assert.True(Lessons.Card(state).Ending == Step(sim, "battle").endings["fought"], "its ending on the card");
        Assert.True(state.Lesson.ScriptedReleased && (Lessons.Pair(state) == null || Lessons.Pair(state).Ships.Count == 0 || !pair.AtSea || sim.AI.Memory(Red).TaskOf(pair.Id) is ReturnTask),
                    "the pair sent home after lesson 6");
        Assert.True(redAloft.Count == 0, $"no red aircraft aloft: {string.Join(", ", redAloft.Take(5))}");
    }

    // (Alpha alone in lesson 4's ring for half a day with the pair placed: no contact, nothing found; lesson 5 waits for
    // the search plane.)
    public static void AlphaAloneDoesNotMeetThePair()
    {
        CampaignSim sim = Start();
        ThroughLessonFour(sim);
        CampaignState state = sim.State;
        bool ended = RunUntil(sim, () => StepOf(sim) != 5 || state.PendingEngagement != null, 12);
        Assert.True(!ended && state.PendingEngagement == null && StepOf(sim) == 5 && !state.Lesson.Ticked.Contains(2),
                    $"no contact, not found ({GeoPoint.DistanceNm(Alpha(sim).Position, Lessons.Pair(state).Position):0} nm apart)");
    }

    // (Blue's KH-11 passing over the pair in lesson 5 writes a firm contact, but it is no unit of the player's: the found
    // tick stays open and lesson 5 goes on.
    public static void ASatellitePassDoesNotFindThePair()
    {
        CampaignSim sim = Start();
        ThroughLessonFour(sim);
        CampaignState state = sim.State;
        TaskForce pair = Lessons.Pair(state);
        state.Now = state.Now.AddMinutes(10);
        sim.Detection.SatelliteFix(Blue, pair, DynamicCampaignMod.Core.Intel.SatelliteOrbits.SourcePrefix + "KH-11 pass", identified: true);
        Assert.True(state.IntelOf(Blue).Contacts.TryGetValue(pair.Id, out Contact c) && c.LastSeen >= state.Lesson.ScriptedAt, "(the pass's contact)");
        Lessons.Check(state, sim.Catalog);
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 5 && !state.Lesson.Ticked.Contains(2), $"a satellite pass: not found, still lesson 5 ({StepOf(sim)}, {string.Join(",", state.Lesson.Ticked)})");
    }

    // The pair stays put across the held enemy's plans for a day (no order, not sent home), Alpha in port; at lesson 6's end, never met, it is
    // taken off the map; met, it is sent home.
    public static void ThePairStaysPutThenGoesHome()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Lesson.Step = 5;
        Lessons.Check(state, sim.Catalog);
        TaskForce pair = Lessons.Pair(state);
        Assert.True(pair != null && Lessons.Scripted(state, pair.Id), "(placed as lesson 5 begins)");
        SideAiState red = sim.AI.Memory(Red);
        for (int i = 0; i < 24; i++)
        {
            sim.Advance(state.Now.AddHours(1));
            red.NextPlan = state.Now;
            sim.AI.Update();
            sim.State.PendingEngagement = null;
            sim.Held = false;
        }
        Assert.True(red.TaskOf(pair.Id) == null && pair.AtSea && GeoPoint.DistanceNm(pair.Position, ContactPoint(sim)) < 0.5, "a day of the held enemy's plans: still there, no order");
        // Never met, the lessons ended (Free play): let go, taken off the map.
        state.Lesson.Step = 6;
        state.Lesson.Ticked.Clear();
        state.Lesson.EngagementId = 0;
        Lessons.Finish(state, sim.Fronts);
        Assert.True(state.TaskForces.All(t => t.Id != pair.Id) && !state.IntelOf(Blue).Contacts.ContainsKey(pair.Id), "never met: taken off the map at the end");

        CampaignSim again = Start();
        CampaignState s2 = again.State;
        s2.Lesson.Step = 6;
        s2.Lesson.ScriptedGroup = 0;
        Lessons.PlaceContact(s2, again.Catalog);
        TaskForce met = Lessons.Pair(s2);
        s2.Lesson.EngagementId = 12345;
        again.AI.Memory(Red).NextPlan = s2.Now;
        again.AI.Update();
        Lessons.Check(s2, again.Catalog);
        Assert.True(StepOf(again) == 7 && s2.Lesson.ScriptedReleased && !Lessons.Scripted(s2, met.Id) && again.AI.Memory(Red).TaskOf(met.Id) is ReturnTask,
                    $"met and settled: lesson 6 over, the pair sent home ({again.AI.Memory(Red).TaskOf(met.Id)?.GetType().Name ?? "no order"})");
        Assert.True(s2.Lesson.Endings["battle"] == "avoided", "no report of it: avoided");
    }

    // ((A lost unit's part skipped with a sentence) The search plane lost in lesson 5: the pair reported, marked in our
    // intelligence, lesson 6 begun with the "planeLost" text; Alpha lost in lesson 4: the lesson ends at once, its sentence on the next card.
    public static void LostUnitsSkipTheirPart()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Lesson.Step = 5;
        Lessons.Check(state, sim.Catalog);
        TaskForce pair = Lessons.Pair(state);
        Orions(sim).Airframes.Clear();
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 6 && state.Lesson.Reported && state.Lesson.Endings["search"] == "planeLost", $"the search plane lost: lesson 6, reported ({StepOf(sim)})");
        Assert.True(state.IntelOf(Blue).Contacts.TryGetValue(pair.Id, out Contact c) && c.Source == "a merchant ship's report", "the pair marked in our intelligence");
        LessonCard card = Lessons.Card(state);
        Assert.True(card.Ending == Step(sim, "search").endings["planeLost"] && card.Skipped.Any(l => l.StartsWith("VP-11 Detachment has been lost")), "the card says so");

        CampaignSim other = Start();
        other.State.Lesson.Step = 4;
        Alpha(other).Ships.Clear();
        Lessons.Check(other.State, other.Catalog);
        Assert.True(StepOf(other) == 5 && Lessons.Card(other.State).Skipped.Any(l => l == "Surface Group Alpha has been lost, so this part of the lesson is skipped."),
                    $"Alpha lost: lesson 4 skipped, said on lesson 5's card ({string.Join(" | ", Lessons.Card(other.State).Skipped)})");
    }

    // ((Lesson 6's other ending) The contact avoided: settled with no report, the ending "avoided", the pair let go.
    public static void AnAvoidedContactEndsLessonSix()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Lesson.Step = 5;
        Lessons.Check(state, sim.Catalog);
        TaskForce pair = Lessons.Pair(state);
        TaskForce alpha = GameMasterWorlds.AtSea(sim, "Surface Group Alpha", GameMasterWorlds.OpenWater(sim, pair.Position, 30));
        Assert.True(RunUntil(sim, () => state.PendingEngagement != null, 4), "(Alpha close by: the contact opens)");
        Lessons.Check(state, sim.Catalog);
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 6 && state.Lesson.EngagementId == state.PendingEngagement.Id,
                    $"met: lesson 6, the contact kept (lesson {StepOf(sim)}, kept {state.Lesson.EngagementId}, pending {state.PendingEngagement?.Id}: {string.Join(", ", state.PendingEngagement?.Contacts.Select(m => $"{m.Name} {m.Id}") ?? new string[0])}; pair {pair.Id}; ticked {string.Join(",", state.Lesson.Ticked)})");
        state.PendingEngagement = null;
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 7 && state.Lesson.Endings["battle"] == "avoided" && state.Lesson.ScriptedReleased, "avoided: the last page, the pair let go");
        Assert.True(Lessons.Card(state).Ending == Step(sim, "battle").endings["avoided"], "its text");
    }

    // --- The enemy during the lessons ------------------------------------------------------------------------------------------------------------

    // A day of lesson 5 with a P-3C searching 150 nm off Saki and another over the pair: no red aircraft armed or aloft, no air task given, no
    // interception or patrol; red still sends no group to sea.
    public static void NoRedAircraftFlyWhileTheLessonsRun()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        state.Lesson.Step = 5;
        Lessons.Check(state, sim.Catalog);
        LaunchOrion(sim);
        LaunchOrion(sim);
        SideAiState red = sim.AI.Memory(Red);
        var bad = new List<string>();
        bool searched = false;
        DateTime end = state.Now.AddDays(1);
        var plans = new List<BattlePlan>();
        while (state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(10));
            if (!searched && state.Flights.Count(f => f.SquadronId == Orions(sim).Id) >= 2)
            {
                List<Flight> orions = state.Flights.Where(f => f.SquadronId == Orions(sim).Id).ToList();
                sim.Missions.Search(orions[0], GeoPoint.Offset(state.Position(state.Base("saki")), 210, 150), Missions.AreaNm);
                sim.Missions.Search(orions[1], ContactPoint(sim), Missions.AreaNm);
                searched = true;
            }
            Fight(sim, plans);
            if (state.Flights.Any(f => f.SideId == Red))
                bad.Add($"{state.Now:dd HH:mm} a red flight aloft");
            if (state.PendingFlights.Any(p => state.Squadron(p.SquadronId)?.SideId == Red))
                bad.Add($"{state.Now:dd HH:mm} a red flight arming");
            if (red.Tasks.OfType<AirMissionTask>().Any())
                bad.Add($"{state.Now:dd HH:mm} a red air task");
            if (bad.Count > 5)
                break;
        }
        Assert.True(searched, "(both P-3Cs searched)");
        Assert.True(bad.Count == 0, $"no red aircraft: {string.Join("; ", bad)}");
        Assert.True(!plans.SelectMany(p => p.Units).Any(u => u.SideId == Red && u.Kind == BattleUnitKind.Aircraft), $"none in its {plans.Count} battles");
        Assert.True(state.Squadrons.Where(s => s.SideId == Red).SelectMany(s => s.Airframes).All(a => a.Status == AirframeStatus.Ready), "every red aircraft on the ground, ready");
        Assert.True(sim.Air.Prepare(state.Squadrons.First(s => s.SideId == Red && s.Airframes.Any()), state.Squadrons.First(s => s.SideId == Red && s.Airframes.Any()).Airframes[0].UnitIni,
                                    sim.Catalog.Aircraft(state.Squadrons.First(s => s.SideId == Red && s.Airframes.Any()).Airframes[0].UnitIni).Loadouts[0].Name, 2, "Test", true, out string why) == null
                    && why == AirOperations.GroundedText, "arming one refused: grounded until Free play");
        // (Off a deck too: CarrierAir.Prepare, the way a relief, a rebase, a front and an older AI task reach a deck.)
        Hull redHull = state.TaskForces.Where(t => t.SideId == Red).SelectMany(t => t.Ships).First();
        Assert.True(sim.Air.Deck.Prepare(redHull, "Ka-27", "Default", 1, "Test", true, out string deckWhy) == null && deckWhy == AirOperations.GroundedText,
                    $"arming off a red deck refused: grounded until Free play ({deckWhy})");
        Lessons.Finish(state, sim.Fronts);
        Assert.True(!Lessons.Grounds(state, Red), "Free play: they fly again");
    }

    // (A front his own landing opened (Thrace's opener made his) stands still while the lessons run, no attack there in two
    // days; Free play opens it now with the others, its surprise whole.
    public static void HisLandingsFrontWaitsForFreePlay()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        LandFrontState thrace = state.Fronts.Front("thrace");
        thrace.Opener = Blue;
        bool attacked = false;
        var plans = new List<BattlePlan>();
        DateTime end = state.Now.AddHours(48);
        while (state.Now < end && !attacked)
        {
            sim.Advance(state.Now.AddMinutes(30));
            Fight(sim, plans);
            attacked = state.Fronts.Divisions.Any(d => d.Attacking != null && sim.Fronts.FrontOf(sim.Fronts.Map.Cell(d.Attacking)) == "thrace");
        }
        Assert.True(!attacked && sim.Fronts.Battle.HeldAtLastHour("thrace"), "his front held while the lessons run");
        string said = Lessons.Finish(state, sim.Fronts);
        Assert.True(said.Contains("Thrace") && said.Contains("Caucasus") && thrace.OpenedAt == state.Now && state.Hold == EnemyHold.Lifted, $"Free play opens it with the others: {said}");
        sim.Advance(state.Now.AddHours(1));
        Fight(sim, plans);
        Assert.True(!sim.Fronts.Battle.HeldAtLastHour("thrace"), "and fought from the next hour");
    }

    // ((None generated, not a backlog released later) Two days of lesson 1: no Admiralty offer of the player's.
    public static void NoAdmiraltyOffersWhileTheLessonsRun()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        var plans = new List<BattlePlan>();
        DateTime end = state.Now.AddDays(2);
        while (state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(30));
            Fight(sim, plans);
        }
        Assert.True(StepOf(sim) == 1, "(still lesson 1)");
        Assert.True(!state.AdmiraltyOrders.Any(o => o.SideId == Blue) && !state.Operations.Any(o => o.SideId == Blue), $"no offer: {state.AdmiraltyOrders.Count(o => o.SideId == Blue)} orders");
    }

    // --- Saves --------------------------------------------------------------------------------------------------------------------------------

    private static string Saved(CampaignState state) => CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.id, Name = "lessons" });

    private static CampaignState Loaded(string json, CampaignDefinition definition)
    {
        CampaignState state = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(state != null && refused == null, $"(loaded: {refused})");
        return state;
    }

    // What a lesson state shows, for comparing a loaded one.
    private static string Print(LessonState l) =>
        $"{l.Step} {l.StepStartedAt:o} {l.Finished} {l.Hidden} {l.SitrepRead} [{string.Join(",", l.Noted.OrderBy(n => n))}] [{string.Join(",", l.Ticked)}] "
        + $"[{string.Join(",", l.Ids.OrderBy(i => i.Key).Select(i => $"{i.Key}={i.Value}"))}] {l.ScriptedGroup} {l.ScriptedReleased} {l.Reported} {l.EngagementId} "
        + $"[{string.Join(",", l.Endings.OrderBy(e => e.Key).Select(e => $"{e.Key}={e.Value}"))}] {l.LastEnding} [{string.Join("|", l.Skipped)}] "
        + $"{l.InsertionOrder} {l.InsertionRefused} {l.Aside} {l.AircraftAtStart} {l.AirSupportOrder} {l.AirSupportRefused} {l.YardClass} {l.YardPrice} {l.Released} {l.YardRead}";

    // A save and load in the middle of each lesson keeps everything of the lessons, and the loaded game goes on from there (its lock the same).
    public static void TheLessonsCrossASaveInEachLesson()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        var seen = new List<int>();
        void Cross(string where)
        {
            CampaignState loaded = Loaded(Saved(state), state.Definition);
            Assert.True(loaded.Lesson != null && Print(loaded.Lesson) == Print(state.Lesson), $"{where}: kept\n  {Print(state.Lesson)}\n  {Print(loaded.Lesson)}");
            foreach (string key in new[] { "clock", $"sortie:{Lessons.IdOf(state, "alpha")}", $"group:{Lessons.IdOf(state, "alpha")}", "order:search", "clock.fastforward" })
                Assert.True(Lessons.Allows(loaded, key) == Lessons.Allows(state, key), $"{where}: {key} the same");
            seen.Add(state.Lesson.Step);
        }
        Lessons.Note(state, Lessons.MapMoved);
        Lessons.Check(state, sim.Catalog);
        Lessons.SetHidden(state, true);
        Cross("lesson 1, its first tick");
        Lessons.Note(state, Lessons.SitrepClosed);
        Lessons.Check(state, sim.Catalog);
        state.Now = state.Now.AddMinutes(10);
        Lessons.Note(state, Lessons.SpeedPicked);
        Lessons.Check(state, sim.Catalog);
        Cross("lesson 2, two ticks");
        Lessons.Note(state, Lessons.ClockPaused);
        Lessons.Check(state, sim.Catalog);
        Lessons.Note(state, "base:istanbul");
        Cross("lesson 3, noted");
        sim.Orders.Sortie(Alpha(sim));
        Alpha(sim).LeavingPortUntil = default;
        Lessons.Check(state, sim.Catalog);
        sim.Missions.Course(Alpha(sim), MarkOf(sim, "orders"), append: false);
        Lessons.Check(state, sim.Catalog);
        Cross("lesson 4, the course given");
        Assert.True(RunUntil(sim, () => StepOf(sim) == 5, 24), "(lesson 5)");
        LaunchOrion(sim);
        Lessons.Check(state, sim.Catalog);
        Cross("lesson 5, the pair placed, launched");
        CampaignState five = Loaded(Saved(state), state.Definition);
        var again = new CampaignSim(five, sim.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        Assert.True(Lessons.Scripted(five, five.Lesson.ScriptedGroup) && five.TaskForces.Any(t => t.Id == five.Lesson.ScriptedGroup && t.AtSea),
                    "the loaded game: the pair at sea, still scripted");
        TaskForce pair = Lessons.Pair(state);
        GameMasterWorlds.AtSea(sim, "Surface Group Alpha", GameMasterWorlds.OpenWater(sim, pair.Position, 30));
        Assert.True(RunUntil(sim, () => state.PendingEngagement != null, 4), "(the contact)");
        Lessons.Check(state, sim.Catalog);
        Lessons.Check(state, sim.Catalog);
        Assert.True(StepOf(sim) == 6 && state.Lesson.EngagementId != 0, "(lesson 6, the contact kept)");
        Cross("lesson 6, the contact pending (the before-battle autosave)");
        Assert.True(seen.SequenceEqual(new[] { 1, 2, 3, 4, 5, 6 }), $"every lesson crossed: {string.Join(",", seen)}");
    }

    // (A tutorial save from before the lessons (held, no lesson state) starts them at lesson 1 when loaded; one from before
    // the hold (neither) plays on with none.
    public static void AnOlderHeldSaveStartsTheLessons()
    {
        CampaignSim sim = Start();
        JObject json = JObject.Parse(Saved(sim.State));
        ((JObject)json["State"]).Property("Lesson").Remove();
        CampaignState older = Loaded(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition);
        Assert.True(older.Lesson == null && older.Hold == EnemyHold.Held, "(read: held, no lessons)");
        var again = new CampaignSim(older, sim.Nav, sim.Catalog);
        Assert.True(older.Lesson != null && older.Lesson.Step == 1 && Lessons.Running(older) && Lessons.IdOf(older, "alpha") == Lessons.IdOf(sim.State, "alpha"),
                    "loaded: the lessons from lesson 1, Alpha found");
        Assert.True(again.State == older, "(the same state)");
        JObject before = JObject.Parse(Saved(sim.State));
        ((JObject)before["State"]).Property("Lesson").Remove();
        ((JObject)before["State"]).Property("Hold").Remove();
        CampaignState prehold = Loaded(before.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition);
        new CampaignSim(prehold, sim.Nav, sim.Catalog);
        Assert.True(prehold.Lesson == null && !Lessons.Running(prehold) && Lessons.Allows(prehold, "clock"), "a save from before the hold: no lessons");
    }

    // (An older held save where the player renamed Surface Group Alpha: loaded, the lessons still name her (the group
    // holding the force's first ship, the Yorktown), not id 0.
    public static void AnOlderSaveWithAlphaRenamedStillFindsHer()
    {
        CampaignSim sim = Start();
        int alpha = Lessons.IdOf(sim.State, "alpha");
        Alpha(sim).Name = "Task Group 60.2";
        JObject json = JObject.Parse(Saved(sim.State));
        ((JObject)json["State"]).Property("Lesson").Remove();
        CampaignState older = Loaded(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition);
        new CampaignSim(older, sim.Nav, sim.Catalog);
        Assert.True(alpha != 0 && Lessons.Running(older) && Lessons.IdOf(older, "alpha") == alpha, $"renamed, still found ({Lessons.IdOf(older, "alpha")}, not {alpha})");
    }

    // (F7's "Lift the enemy's hold" while the lessons run ends them too, so the lock never stays on with the enemy awake;
    // pressed again, it says the hold is already lifted.
    public static void TheF7LiftEndsTheLessons()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Assert.True(Lessons.Running(state) && !Lessons.Allows(state, "panel.shipyard"), "(the lessons run, the Shipyard locked)");
        string said = ExerciseControl.LiftHold(state, sim.Fronts);
        Assert.True(state.Hold == EnemyHold.Lifted && state.Lesson.Finished && !Lessons.Running(state) && Lessons.Allows(state, "panel.shipyard")
                    && Lessons.Allows(state, "clock.fastforward") && said.StartsWith("The enemy's hold is lifted") && said.Contains("The lessons are over too"), $"lifted, the lessons over: {said}");
        Assert.True(ExerciseControl.LiftHold(state, sim.Fronts).Contains("already lifted"), "once");
    }

    // --- Lessons 7 to 10 -------------------------------------------------------------------------------------------------------------------------

    private static TaskForce Group(CampaignSim sim, string key) => sim.State.TaskForces.FirstOrDefault(t => t.Id == Lessons.IdOf(sim.State, key));

    private static Squadron Hornets(CampaignSim sim) => sim.State.Squadron(Lessons.IdOf(sim.State, "vmfa314"));

    // The lesson `id` begun as the one before it ends (its ticks all filled, then the UI's Check: lesson 7's order raised, lesson 9's aircraft
    // counted, as when it is reached by play).
    private static void BeginAt(CampaignSim sim, string id)
    {
        CampaignState state = sim.State;
        int at = state.Definition.lessons.steps.FindIndex(s => s.id == id) + 1;
        state.Lesson.Step = at - 1;
        state.Lesson.Ticked.Clear();
        state.Lesson.Ticked.AddRange(Enumerable.Range(0, state.Definition.lessons.steps[at - 2].tasks.Count));
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == at && state.Lesson.Ticked.Count == 0, $"(lesson {at}, {id}, begun: at {StepOf(sim)})");
    }

    // A lesson ended with `ending`, the next begun, the ending's sentence on its card.
    private static void Ends(CampaignSim sim, string lesson, string ending, int next)
    {
        string got = sim.State.Lesson.Endings.TryGetValue(lesson, out string e) ? e : "none";
        Assert.True(StepOf(sim) == next && got == ending && Lessons.Card(sim.State).Ending == Step(sim, lesson).endings[ending],
                    $"{lesson} ended \"{ending}\" (lesson {StepOf(sim)}, ending {got})");
    }

    // The insertion's battle played and applied, SealOrderTests' way: the team gone or not, the boat found or not, sunk or not.
    private static void RunIn(CampaignSim sim, bool teamAway, bool blown = false, bool sunk = false)
    {
        Engagement engagement = sim.State.PendingEngagement;
        TaskForce boat = sim.State.TaskForces.First(t => t.Id == engagement.Insertion.TaskForceId);
        var deployment = new Deployment();
        deployment.TaskForces.Add(boat);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        engagement.Insertion.TeamAway = teamAway;
        engagement.Insertion.Blown = blown;
        sim.Battles.Apply(plan, new HashSet<string>(sunk ? engagement.Insertion.Boats : Enumerable.Empty<string>()), 0.5);
        sim.State.PendingEngagement = null;
    }

    // Lesson 7 begun, its order accepted, Submarine Patrol East put at sea between the ring and its way out and the clock run until her run in's
    // contact opens.
    private static AdmiraltyOrder ToTheRunIn(CampaignSim sim)
    {
        BeginAt(sim, "seal");
        AdmiraltyOrder order = Lessons.InsertionOrder(sim.State);
        Assert.True(order != null && sim.Admiralty.Accept(order) == null, $"(the order accepted: {sim.State.Lesson.InsertionRefused})");
        TaskForce east = GameMasterWorlds.AtSea(sim, "Submarine Patrol East", GeoPoint.Midpoint(order.SealRing, order.SealWayOut));
        sim.Missions.Course(east, order.SealRing, append: false);
        Assert.True(RunUntil(sim, () => sim.State.PendingEngagement?.Insertion?.OrderId == order.Id, 6), "(the run in's contact)");
        return order;
    }

    // Lesson 7 as the player plays it: exactly one order raised as it begins, the SEAL insertion by Submarine Patrol East (Philadelphia, (already at sea,
    // ready) at sea south-west of the ring from the start) off Novorossiysk, offered with its paper; ACCEPT ticks the
    // first line; her course into the red ring the second, with no Sortie; the clock run until the run in's contact; the team away and the boat
    // out: "done", lesson 8, whose card says the team is watching.
    public static void LessonSevenRaisesOneInsertionAndRunsItThrough()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "seal");
        AdmiraltyOrder order = Lessons.InsertionOrder(state);
        TaskForce east = Group(sim, "east");
        Assert.True(state.AdmiraltyOrders.Count(o => o.SideId == Blue) == 1 && order != null && order.Kind == OrderKind.SealInsertion && order.Status == OrderStatus.Offered
                    && order.BaseId == "novorossiysk" && order.SealGroupId == east.Id && east.Ships.Single().Name == "Philadelphia SSN-690" && east.AtSea && east.Route.Count == 0,
                    $"one order, offered, for Submarine Patrol East at sea ({state.Lesson.InsertionRefused})");
        LessonCard card = Lessons.Card(state);
        Assert.True(card.Title == "Special forces" && card.Bases.Count == 0 && card.Mark == null && card.Text == Step(sim, "seal").text, "its card: no port bracketed, the order's own ring");
        Assert.True(Lessons.Allows(state, "panel.admiralty") && Lessons.Allows(state, $"sortie:{east.Id}") && Lessons.Allows(state, $"group:{east.Id}") && Lessons.Allows(state, "order:course")
                    && !Lessons.Allows(state, "admiralty.plan") && !Lessons.Allows(state, "admiralty.command") && !Lessons.Allows(state, "panel.intel"), "the lock: the window, her Sortie and orders");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.Count == 0 && state.Lesson.InsertionOrder == order.Id && state.AdmiraltyOrders.Count(o => o.SideId == Blue) == 1, "offered: nothing ticked, none raised again");
        Assert.True(sim.Admiralty.Accept(order) == null, "(ACCEPT)");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), "accepted, she has no course yet: tick 1 alone");
        Assert.True(sim.Missions.Course(east, order.SealRing, append: false) == null, "(her course into the ring, from where she is)");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }), $"her course ending in the ring: tick 2 ({string.Join(",", state.Lesson.Ticked)})");
        Assert.True(RunUntil(sim, () => state.PendingEngagement?.Insertion?.OrderId == order.Id, 48),
                    $"the run in's contact ({GeoPoint.DistanceNm(east.Position, order.SealRing):0} nm off; pending: {state.PendingEngagement?.Announcement})");
        Assert.True(sim.Admiralty.InsertionStage(order.Id) == SealStage.Started && StepOf(sim) == 7, "started, still lesson 7");
        RunIn(sim, teamAway: true);
        Lessons.Check(sim);
        Ends(sim, "seal", "done", 8);
        Lessons.Check(sim);
        Assert.True(state.Lesson.Aside == "watching" && Lessons.Card(state).Text == $"{Step(sim, "intel").text} {Step(sim, "intel").asides["watching"]}", "lesson 8: the team watching, said on its card");
        state.Now = state.Seal.ReconUntil.AddMinutes(1);
        Lessons.Check(sim);
        Assert.True(state.Lesson.Aside == null && Lessons.Card(state).Text == Step(sim, "intel").text, "the watch over: the aside gone");
    }

    // Each way lesson 7's order ends gives the lesson its ending and sentence: found before the team went ("failed"), the team away and the boat
    // lost ("part"), declined, its offer left to lapse. Leaving the battle before the team went, or Break off, is no end: the order stays open and
    // the card says to take her beyond 12 nm and back; out and back, a new run in carries it out.
    public static void LessonSevenEndsEveryWayTheOrderEnds()
    {
        CampaignSim blown = Start();
        ToTheRunIn(blown);
        RunIn(blown, teamAway: false, blown: true);
        Lessons.Check(blown);
        Ends(blown, "seal", "failed", 8);

        CampaignSim part = Start();
        ToTheRunIn(part);
        RunIn(part, teamAway: true, sunk: true);
        Lessons.Check(part);
        Ends(part, "seal", "part", 8);

        CampaignSim declined = Start();
        BeginAt(declined, "seal");
        Assert.True(declined.Admiralty.Decline(Lessons.InsertionOrder(declined.State)) == null, "(DECLINE)");
        Lessons.Check(declined);
        Ends(declined, "seal", "declined", 8);

        CampaignSim lapsed = Start();
        BeginAt(lapsed, "seal");
        Assert.True(RunUntil(lapsed, () => StepOf(lapsed) == 8, 14), "(left unanswered)");
        Ends(lapsed, "seal", "lapsed", 8);

        CampaignSim left = Start();
        CampaignState state = left.State;
        AdmiraltyOrder order = ToTheRunIn(left);
        RunIn(left, teamAway: false);
        Lessons.Check(left);
        string aside = Step(left, "seal").asides["stoodOff"];
        Assert.True(StepOf(left) == 7 && order.Status == OrderStatus.Active && order.SealStoodOff && state.Lesson.Aside == "stoodOff" && Lessons.Card(state).Text.EndsWith(aside),
                    "left before the team went: still lesson 7, the card says to go out and back");
        TaskForce east = GameMasterWorlds.AtSea(left, "Submarine Patrol East", GameMasterWorlds.OpenWater(left, order.SealRing, 20));
        RunUntil(left, () => !order.SealStoodOff, 1);
        Assert.True(!order.SealStoodOff && state.Lesson.Aside == null, "out beyond 12 nm: ready again, the aside gone");
        left.Missions.Course(east, order.SealRing, append: false);
        Assert.True(RunUntil(left, () => state.PendingEngagement?.Insertion?.OrderId == order.Id, 12), "(back in: a new run in)");
        Assert.True(left.Admiralty.SealBreakOff(state.PendingEngagement) == null, "(Break off)");
        Lessons.Check(left);
        Assert.True(StepOf(left) == 7 && order.Status == OrderStatus.Active && state.Lesson.Aside == "stoodOff", "broken off: still lesson 7, the aside again");
        GameMasterWorlds.AtSea(left, "Submarine Patrol East", GameMasterWorlds.OpenWater(left, order.SealRing, 20));
        RunUntil(left, () => !order.SealStoodOff, 1);
        left.Missions.Course(east, order.SealRing, append: false);
        Assert.True(RunUntil(left, () => state.PendingEngagement?.Insertion?.OrderId == order.Id, 12), "(in again)");
        RunIn(left, teamAway: true);
        Lessons.Check(left);
        Ends(left, "seal", "done", 8);
    }

    // ((Lesson 7 raises exactly one order and no other offer is made over two days; an insertion under way is still ended by its
    // deadline while the lessons run) Accepted and Submarine Patrol East left where she starts (at sea, 80 nm short of the ring,
    // beyond the 12 nm at which the run in opens): two days on, his only order is the insertion, no operation, no rescue; at its deadline it
    // fails ("late"), and lesson 7 ends with it.
    public static void LessonSevenMakesNoOtherOfferAndItsDeadlineStillEndsIt()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "seal");
        AdmiraltyOrder order = Lessons.InsertionOrder(state);
        sim.Admiralty.Accept(order);
        var plans = new List<BattlePlan>();
        DateTime twoDays = state.Now.AddDays(2);
        while (state.Now < twoDays)
        {
            sim.Advance(state.Now.AddMinutes(30));
            Fight(sim, plans);
        }
        Assert.True(state.AdmiraltyOrders.Count(o => o.SideId == Blue) == 1 && !state.Operations.Any(o => o.SideId == Blue) && order.Status == OrderStatus.Active && StepOf(sim) == 7,
                    $"two days: one order, under way, no other offer ({state.AdmiraltyOrders.Count(o => o.SideId == Blue)} orders, {state.Operations.Count(o => o.SideId == Blue)} operations)");
        Assert.True(RunUntil(sim, () => StepOf(sim) == 8, 24 * 4), $"(its deadline {order.Deadline:dd HH:mm}, now {state.Now:dd HH:mm}, {order.Status})");
        Assert.True(order.Status == OrderStatus.Failed && state.Outcomes.Any(o => o.OrderId == order.Id), "failed at its deadline, its paper written");
        Ends(sim, "seal", "late", 8);
        Assert.True(state.AdmiraltyOrders.Count(o => o.SideId == Blue) == 1, "and still no other offer");
    }

    // ((Tutorial fixes: the submarine meant for the insertion is already at sea, ready)
    // Submarine Patrol East starts at sea, 43.53 N 36.70 E: on the straight line from Sinop to the order's ring off Novorossiysk, 80 nm short of
    // it (113 nm out of Sinop), in water 2,183 m deep with a clear run in. Ready: at sea from the first second with no port, her own to order (no
    // commander runs her), fuelled and armed as she left the yard. And left alone while the enemy is held: the one thing that acts on a boat at
    // sea then is LaneAttrition (every six hours a submarine within Lanes.CorridorNm and half a sample, 52.5 nm, of an enemy lane goes for its
    // traffic, and the lane's security drifts for her; neither asks the hold). Red's Sevastopol-Novorossiysk lane as the network really lays it
    // is 62 nm from her, 9.5 nm clear (the first proposal, 70 nm short at 43.67 N 36.84 E, was 54.3 nm from it: 1.8 nm clear, less than a
    // heightmap pixel, so she starts 10 nm further back). Three days of clock in lesson 1 leave her where she is with no contact, no sinking, no
    // attack queued and nothing of hers in the enemy's picture. Lesson 7 then asks for no Sortie: ACCEPT and her course into the ring tick its
    // first two lines, the run in opens within two hours of the campaign's clock, and its card says where she is.
    public static void TheInsertionBoatStartsAtSeaReadyAndIsLeftAlone()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        NavGrid nav = GameMasterWorlds.Nav(Tutorial);
        var at = new GeoPoint(43.53, 36.70);
        TaskForce east = Group(sim, "east");
        Hull boat = east.Ships.Single();
        ShipSpec spec = sim.Catalog.Ship(boat.UnitIni);
        Assert.True(east.Name == "Submarine Patrol East" && boat.Name == "Philadelphia SSN-690" && east.AtSea && east.PortId == null && GeoPoint.DistanceNm(east.Position, at) < 0.01
                    && east.SailedFrom == "sinop" && boat.HomeId == "sinop" && east.Route.Count == 0 && east.Mission == null,
                    $"at sea at the start, Sinop her home ({east.Position.Lat:0.##} N {east.Position.Lon:0.##} E, port {east.PortId})");
        Assert.True(spec.Nuclear && boat.Fuel >= 0.999 && boat.Damage == 0 && spec.Ammo.All(a => boat.Ammo.TryGetValue(a.Key, out int n) && n == a.Value) && state.Command?.Automatic(east.Id) != true,
                    $"ready: fuel {boat.Fuel:0.##}, her standard weapons aboard, his own to order");
        // (Where: deep, open water round her.)
        int depth = nav.DepthM(at), shallowest = Enumerable.Range(0, 24).SelectMany(i => new[] { 5.0, 10 }.Select(nm => nav.DepthM(GeoPoint.Offset(at, i * 15, nm)))).Min();
        Assert.True(nav.IsOpenWater(at, 200) && depth >= 2000 && shallowest >= 1500, $"deep open water: {depth} m, {shallowest} m the shallowest within 10 nm");
        // (No enemy lane in a submarine's reach: nothing for LaneAttrition.Attacks to queue, no lane of theirs drifting for her.)
        double reach = Lanes.CorridorNm + LaneNetwork.SampleNm / 2;
        List<LaneSegment> theirs = sim.Lanes.Network.SegmentsOf(Red).ToList();
        double nearest = theirs.Min(s => s.DistanceNm(at));
        Assert.True(theirs.Count > 0 && sim.Lanes.Network.Nearest(Red, at, reach) == null && !sim.Lanes.Network.Near(Red, at, reach).Any() && nearest >= reach + 6,
                    $"no red lane within {reach:0.#} nm of her: the nearest {nearest:0.#} nm off");
        // (Three days of clock in lesson 1: she stays, nothing meets her.)
        double tonnage = state.SeaLanes.TonnageOf(Red);
        int messages = state.Messages.Count;
        DateTime end = state.Now.AddDays(3);
        while (state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(30));
            Lessons.Check(sim);
            Assert.True(state.PendingEngagement == null && state.SeaLanes.AttacksDue.Count == 0, $"{state.Now:dd HH:mm}: no contact, no lane attack queued ({state.PendingEngagement?.Announcement})");
            sim.State.PendingMerge = null;
            sim.Held = false;
        }
        Assert.True(StepOf(sim) == 1 && east.AtSea && GeoPoint.DistanceNm(east.Position, at) < 0.01 && east.Ships.Count == 1 && boat.Damage == 0 && boat.Fuel >= 0.999,
                    $"three days on: still there, whole ({GeoPoint.DistanceNm(east.Position, at):0.#} nm off, fuel {boat.Fuel:0.##})");
        Assert.True(state.SeaLanes.Sinkings.Count == 0 && state.SeaLanes.TonnageOf(Red) >= tonnage && !state.IntelOf(Red).Contacts.ContainsKey(east.Id)
                    && !state.Messages.Skip(messages).Any(m => m.Text.Contains("Submarine Patrol East") || m.Text.Contains("Philadelphia") || m.Text.Contains("sank")),
                    $"no sinking, nothing of her in the enemy's picture, no word of her: {string.Join(" | ", state.Messages.Skip(messages).Select(m => m.Text).Take(6))}");
        // (The run in from there: lesson 7's order, its ring 80 nm on along the line out of Sinop, water 200 m deep or more to the ring's edge
        // and a submarine's depth into it, one straight leg; the card says where she is and asks for no Sortie.)
        CampaignSim seven = Start();
        BeginAt(seven, "seal");
        AdmiraltyOrder order = Lessons.InsertionOrder(seven.State);
        TaskForce hers = Group(seven, "east");
        GeoPoint sinop = seven.State.Position(seven.State.Base("sinop"));
        double toRing = GeoPoint.DistanceNm(at, order.SealRing), fromSinop = GeoPoint.DistanceNm(sinop, at);
        GeoPoint edge = GeoPoint.Offset(order.SealRing, GeoPoint.BearingDeg(order.SealRing, at), Admiralty.SealStartNm);
        Assert.True(order != null && order.SealGroupId == hers.Id && order.Status == OrderStatus.Offered && Math.Abs(toRing - 80) < 1 && Math.Abs(fromSinop - 113) < 1
                    && Math.Abs(GeoPoint.BearingDeg(sinop, order.SealRing) - GeoPoint.BearingDeg(at, order.SealRing)) < 2
                    && nav.DeepLine(at, edge, 200) && nav.DeepLine(at, order.SealRing, NavGrid.SubmarineDepthM),
                    $"the order is hers, its ring {toRing:0.#} nm on along the line out of Sinop ({fromSinop:0.#} nm), deep water all the way");
        LessonDefinition lesson = Step(seven, "seal");
        double bearing = GeoPoint.BearingDeg(order.SealRing, at);
        Assert.True(lesson.text.Contains("Submarine Patrol East is already at sea, about 80 nm south-west of the red ring off Novorossiysk.") && bearing > 195 && bearing < 255
                    && lesson.tasks.Count == 3 && lesson.tasks.All(t => !t.text.Contains("Sortie") && !t.text.Contains("Sinop")) && lesson.tasks[1].text.StartsWith("Select Submarine Patrol East, at sea south-west of the red ring")
                    && lesson.bases.Count == 0 && Lessons.Card(seven.State).Bases.Count == 0,
                    $"the card says where she is (bearing {bearing:0} from the ring) and asks for no Sortie; no port bracketed");
        Assert.True(seven.Admiralty.Accept(order) == null && seven.Missions.Course(hers, order.SealRing, append: false) == null, "(ACCEPT, her course into the ring)");
        double sail = hers.Route.Select(r => r.Point).Aggregate((Nm: 0.0, From: hers.Position), (a, p) => (a.Nm + GeoPoint.DistanceNm(a.From, p), p)).Nm;
        Assert.True(sail <= toRing * 1.05 + 1, $"a straight run in: {sail:0.#} nm sailed for {toRing:0.#}");
        Lessons.Check(seven);
        Assert.True(seven.State.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }), "accepted and her course set from where she is: ticks 1 and 2, no Sortie");
        DateTime from = seven.State.Now;
        Assert.True(RunUntil(seven, () => seven.State.PendingEngagement?.Insertion?.OrderId == order.Id, 6), "(the run in's contact)");
        Assert.True((seven.State.Now - from).TotalHours <= 2, $"the run in opens {(seven.State.Now - from).TotalMinutes:0} minutes of the campaign's clock after her order");
    }

    // ((A group lost before its lesson: the lesson skipped with a sentence) Submarine Patrol East lost before lesson 7: no order raised,
    // the lesson skipped at once, its sentence on lesson 8's card.
    public static void LessonSevenWithItsBoatLostIsSkipped()
    {
        CampaignSim sim = Start();
        Group(sim, "east").Ships.Clear();
        BeginAt(sim, "seal");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 8 && !sim.State.AdmiraltyOrders.Any(o => o.SideId == Blue) && sim.State.Lesson.InsertionOrder == 0
                    && Lessons.Card(sim.State).Skipped.Contains("Submarine Patrol East has been lost, so this part of the lesson is skipped."), $"skipped ({StepOf(sim)})");
    }

    // Lesson 8 on the UI's notes: the window open, SATELLITES, then a base picked on ORDER OF BATTLE: another base does not end it, Novorossiysk
    // does; a pick made before the lesson does not count. No team ashore: no aside. It opens Intelligence.
    public static void LessonEightEndsOnNovorossiyskPicked()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "seal");
        Lessons.Note(state, Lessons.IntelBase + "novorossiysk");
        Assert.True(!Lessons.Allows(state, "panel.intel"), "lesson 7: Intelligence shut");
        BeginAt(sim, "intel");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 8 && state.Lesson.Ticked.Count == 0 && state.Lesson.Aside == null && Lessons.Card(state).Text == Step(sim, "intel").text && Lessons.Allows(state, "panel.intel"),
                    "lesson 8: nothing ticked by a pick before it, no aside, Intelligence open");
        Lessons.Note(state, Lessons.IntelOpened);
        Lessons.Check(sim);
        Lessons.Note(state, Lessons.IntelSatellites);
        Lessons.Check(sim);
        Lessons.Note(state, Lessons.IntelBase + "odessa");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 8 && state.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }), $"opened, SATELLITES, Odessa picked: two ticks ({string.Join(",", state.Lesson.Ticked)})");
        Lessons.Note(state, Lessons.IntelBase + "novorossiysk");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 9 && Lessons.Card(state).Title == "Air strike", "Novorossiysk picked: lesson 9");
    }

    // Lesson 9 through the real simulation: four F/A-18As of VMFA-314 armed with Strike and launched at Sinop Airfield, Strike a base on Varna once
    // airborne, the clock run to the strike's report: "struck". The last tick not true before the launch; no red aircraft in the air.
    public static void LessonNineStrikesVarna()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "strike");
        Squadron hornets = Hornets(sim);
        Assert.True(state.Lesson.AircraftAtStart == hornets.Airframes.Count && hornets.Airframes.Count == 12, $"(its 12 aircraft counted: {state.Lesson.AircraftAtStart})");
        LessonCard card = Lessons.Card(state);
        Assert.True(card.Bases.SequenceEqual(new[] { "sinop_field", "varna" }), "Sinop Airfield and Varna bracketed");
        Assert.True(Lessons.Allows(state, $"launch:{hornets.Id}") && Lessons.Allows(state, "loadout:usn_fa-18a:Strike") && !Lessons.Allows(state, "loadout:usn_fa-18a:AntiShip")
                    && !Lessons.Allows(state, $"ready:{hornets.Id}") && Lessons.Allows(state, "order:strike:varna") && !Lessons.Allows(state, "order:strike:odessa")
                    && !Lessons.Allows(state, "order:fly") && !Lessons.Allows(state, "order:rtb"), "the lock: LAUNCH, Strike, Strike a base on Varna; not READY, another loadout or base, Fly here, RTB");
        RunUntil(sim, () => false, 1);
        Assert.True(StepOf(sim) == 9 && state.Lesson.Ticked.Count == 0, "an hour with nothing launched: nothing ticked");
        PendingFlight pending = sim.Air.Prepare(hornets, "usn_fa-18a", "Strike", 4, "Hornet 1", launchWhenReady: true, out string refused);
        Assert.True(pending != null, $"(four armed with Strike: {refused})");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), "LAUNCH: tick 1");
        Assert.True(RunUntil(sim, () => state.Flights.Any(f => f.SquadronId == hornets.Id), 6), "(airborne)");
        Flight flight = state.Flights.First(f => f.SquadronId == hornets.Id);
        Assert.True(flight.Airframes.Count == 4 && sim.Missions.StrikeBase(flight, state.Base("varna")) == null, $"(Strike a base, Varna: {sim.Strikes.Refused(flight, state.Base("varna"))})");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }), "ordered: tick 2");
        bool redAloft = false;
        Assert.True(RunUntil(sim, () => StepOf(sim) == 10, 12, () => redAloft |= state.Flights.Any(f => f.SideId == Red)), $"the strike flown ({flight.Mission?.Kind}, {state.Now:dd HH:mm})");
        Ends(sim, "strike", "struck", 10);
        Assert.True(state.Reports.Any(r => r.StrikeOn == "Varna" && r.Striker == Blue) && !redAloft, "its report; no red aircraft aloft");
    }

    // Lesson 9's other endings: the flight sent home with nothing done ("back"), and the flight gone with its aircraft ("lost").
    public static void LessonNineEndsBackOrLost()
    {
        foreach (string ending in new[] { "back", "lost" })
        {
            CampaignSim sim = Start();
            CampaignState state = sim.State;
            BeginAt(sim, "strike");
            Squadron hornets = Hornets(sim);
            Assert.True(sim.Air.Prepare(hornets, "usn_fa-18a", "Strike", 4, "Hornet 1", launchWhenReady: true, out string refused) != null, refused);
            Lessons.Check(sim);
            Assert.True(RunUntil(sim, () => state.Flights.Any(f => f.SquadronId == hornets.Id), 6), "(airborne)");
            Flight flight = state.Flights.First(f => f.SquadronId == hornets.Id);
            if (ending == "back")
                sim.Orders.ReturnToBase(flight);
            else
            {
                // (Shot down: the flight and its aircraft gone, as a battle's losses take them.)
                foreach (Airframe airframe in flight.Airframes)
                    hornets.Airframes.Remove(airframe);
                state.Flights.Remove(flight);
            }
            Assert.True(RunUntil(sim, () => StepOf(sim) == 10, 12), $"({ending}: lesson 10)");
            Ends(sim, "strike", ending, 10);
            // ("lost" also covers a flight shot down whole on the way, as here: its text must not say it came home.)
            if (ending == "lost")
                Assert.True(!Step(sim, "strike").endings["lost"].Contains("came home"), "nothing came home: the text says so");
        }
    }

    // Lesson 10 as the player plays it, the approach and the battle ashore fought as the long run fights them: Charlie's Sortie, Invade Varna,
    // Alpha's Cover a landing, each its tick; the landing over: Varna ours ("taken") or called off with its troops aboard, Invade still open.
    // (A landing that goes on to its battle ashore needs the HMMWV TOW the snapshot lacks: the catalogue lends it (AshoreCatalog),
    // as the whole run does.)
    public static void LessonTenLandsAtVarna()
    {
        CampaignSim sim = Start(new AshoreCatalog(RatingsTests.CatalogOf(1985)));
        CampaignState state = sim.State;
        BeginAt(sim, "landing");
        TaskForce charlie = Group(sim, "charlie"), alpha = Alpha(sim);
        BaseDefinition varna = state.Base("varna");
        Assert.True(Lessons.Card(state).Bases.SequenceEqual(new[] { "istanbul", "varna" }) && Lessons.Allows(state, $"sortie:{charlie.Id}") && Lessons.Allows(state, "order:invade:varna")
                    && !Lessons.Allows(state, "order:invade:odessa") && !Lessons.Allows(state, "order:landbeach") && Lessons.Allows(state, $"order:coverlanding:{charlie.Id}"), "its card and lock");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.Count == 0, "Charlie in port: nothing ticked");
        sim.Orders.Sortie(charlie);
        charlie.LeavingPortUntil = default;
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), "Charlie at sea: tick 1");
        Assert.True(sim.Missions.Invade(charlie, varna) == null, "(Invade Varna)");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }), "Invade: tick 2");
        if (!alpha.AtSea)
            sim.Orders.Sortie(alpha);
        alpha.LeavingPortUntil = default;
        Assert.True(sim.Missions.CoverLanding(alpha, charlie) == null, "(Alpha: Cover a landing on Charlie)");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1, 2 }), "covering: tick 3");
        var plans = new List<BattlePlan>();
        DateTime end = state.Now.AddDays(3);
        while (StepOf(sim) == 10 && state.Now < end)
        {
            sim.Advance(state.Now.AddMinutes(10));
            Fight(sim, plans);
            Lessons.Check(sim);
        }
        string ending = state.Lesson.Endings.TryGetValue("landing", out string e) ? e : "none";
        Assert.True(StepOf(sim) == 11 && (ending == "taken" || ending == "called") && Lessons.Card(state).Ending == Step(sim, "landing").endings[ending],
                    $"the landing over: {ending} ({plans.Count} battles, Varna {state.OwnerOf("varna")})");
        Assert.True(plans.Count > 0 && !plans.SelectMany(p => p.Units).Any(u => u.SideId == Red && u.Kind == BattleUnitKind.Aircraft), "fought, no red aircraft in it");
        Assert.True(ending == "taken" ? state.OwnerOf("varna") == Blue : charlie.Mission?.Kind != MissionKind.Invade && sim.Invasions.Battalions(charlie) > 0 && Lessons.Allows(state, "order:invade:varna"),
                    "taken: Varna ours; called off: her troops aboard, Invade still open");
    }

    // Lesson 10 begun with Charlie at sea on Invade Varna.
    private static TaskForce ToVarna(CampaignSim sim)
    {
        BeginAt(sim, "landing");
        TaskForce charlie = Group(sim, "charlie");
        sim.Orders.Sortie(charlie);
        charlie.LeavingPortUntil = default;
        Assert.True(sim.Missions.Invade(charlie, sim.State.Base("varna")) == null, "(Invade Varna)");
        Lessons.Check(sim);
        return charlie;
    }

    // Lesson 10's every ending: Varna taken; called off with the troops aboard (a lost battle's withdrawal ends her Invade, Battles.SailAway;
    // Invade stays open); no battalion left
    // ("empty"); Charlie sunk after Invade ("gone"); Alpha lost (her part skipped, the lesson goes on); Charlie lost before the lesson (skipped).
    // A stall ashore or Call off keeps her Invade: not over.
    public static void LessonTenEndsEveryWayTheLandingEnds()
    {
        CampaignSim taken = Start();
        ToVarna(taken);
        taken.State.BaseOwner["varna"] = Blue;
        Lessons.Check(taken);
        Ends(taken, "landing", "taken", 11);

        CampaignSim called = Start();
        TaskForce charlie = ToVarna(called);
        called.State.Now = called.State.Now.AddHours(2);
        Lessons.Check(called);
        Assert.True(StepOf(called) == 10, "still on Invade (a stall or Call off keeps it): not over");
        charlie.Mission = null;
        Lessons.Check(called);
        Ends(called, "landing", "called", 11);
        Assert.True(Lessons.Allows(called.State, "order:invade:varna") && Lessons.Allows(called.State, $"group:{charlie.Id}"), "Invade still open after");

        CampaignSim empty = Start();
        charlie = ToVarna(empty);
        foreach (Hull ship in charlie.Ships)
            empty.State.WornLifts.Add(new WornLift { ShipId = ship.Id });
        charlie.Mission = null;
        Lessons.Check(empty);
        Ends(empty, "landing", "empty", 11);

        CampaignSim gone = Start();
        ToVarna(gone).Ships.Clear();
        Lessons.Check(gone);
        Ends(gone, "landing", "gone", 11);
        Assert.True(Lessons.Card(gone.State).Skipped.Count == 0, "gone after Invade: an ending, no part skipped");

        CampaignSim noAlpha = Start();
        ToVarna(noAlpha);
        Alpha(noAlpha).Ships.Clear();
        Lessons.Check(noAlpha);
        Assert.True(StepOf(noAlpha) == 10 && noAlpha.State.Lesson.Ticked.Contains(2) && Lessons.Card(noAlpha.State).Skipped.Contains("Surface Group Alpha has been lost, so this part of the lesson is skipped."),
                    "Alpha lost: the cover skipped with its sentence, the landing goes on");

        CampaignSim noCharlie = Start();
        Group(noCharlie, "charlie").Ships.Clear();
        BeginAt(noCharlie, "landing");
        Lessons.Check(noCharlie);
        Assert.True(StepOf(noCharlie) == 11 && !noCharlie.State.Lesson.Endings.ContainsKey("landing")
                    && Lessons.Card(noCharlie.State).Skipped.Contains("Landing Group Charlie has been lost, so this part of the lesson is skipped."), "Charlie lost before it: skipped");
    }

    // ((No stale line "the group can no longer take it") Charlie's Invade ended by the battle at the approach (as Battles.Retreat
    // ends it): the report says her troops are still aboard and Invade can be given again.
    public static void ARetreatedLandingSaysItsTroopsAreStillAboard()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "landing");
        BaseDefinition varna = state.Base("varna");
        TaskForce charlie = GameMasterWorlds.AtSea(sim, "Landing Group Charlie", GameMasterWorlds.OpenWater(sim, state.Position(varna), 60));
        Assert.True(sim.Missions.Invade(charlie, varna) == null, "(Invade Varna)");
        Assert.True(RunUntil(sim, () => state.PendingEngagement?.Landing?.Approach == true, 12), "(the approach's contact)");
        charlie.Mission = null;
        Fight(sim, new List<BattlePlan>());
        int aboard = sim.Invasions.Battalions(charlie);
        string said = state.Messages.LastOrDefault(m => m.Text.StartsWith("Our landing on Varna is"))?.Text;
        Assert.True(aboard > 0 ? said.StartsWith($"Our landing on Varna is called off: Landing Group Charlie still has {aboard} battalion") && said.EndsWith("give Invade again to go back in.")
                                : said.EndsWith("the group can no longer take it."), $"({aboard} aboard) {said}");
    }

    // A save and load in the middle of each of lessons 7 to 10, the game played on from the loaded save each time: lesson 7 with the order under
    // way and the boat on her way, lesson 8 with the window opened, lesson 9 with the flight on the line, lesson 10 with Charlie on Invade.
    public static void LessonsSevenToTenCrossASave()
    {
        CampaignSim sim = Start();
        CampaignSim Reload(string where)
        {
            CampaignState state = sim.State;
            CampaignState loaded = Loaded(Saved(state), state.Definition);
            Assert.True(loaded.Lesson != null && Print(loaded.Lesson) == Print(state.Lesson), $"{where}: kept\n  {Print(state.Lesson)}\n  {Print(loaded.Lesson)}");
            var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
            again.Weather.Sample = (p, utc) => default;
            Lessons.Check(again);
            Assert.True(Print(loaded.Lesson) == Print(state.Lesson), $"{where}: the loaded game's first check changes nothing\n  {Print(state.Lesson)}\n  {Print(loaded.Lesson)}");
            return again;
        }
        BeginAt(sim, "seal");
        AdmiraltyOrder order = Lessons.InsertionOrder(sim.State);
        sim.Admiralty.Accept(order);
        // (She is at sea from the start: her course alone.)
        TaskForce east = Group(sim, "east");
        Assert.True(east.AtSea && sim.Missions.Course(east, order.SealRing, append: false) == null, "(her course into the ring)");
        Lessons.Check(sim);
        sim = Reload("lesson 7, under way");
        Assert.True(Lessons.InsertionOrder(sim.State)?.Status == OrderStatus.Active && sim.State.AdmiraltyOrders.Count(o => o.SideId == Blue) == 1, "lesson 7: the order still under way, none raised again");
        Assert.True(RunUntil(sim, () => sim.State.PendingEngagement?.Insertion != null, 48), "(the run in, in the loaded game)");
        RunIn(sim, teamAway: true);
        Lessons.Check(sim);
        Ends(sim, "seal", "done", 8);
        Lessons.Note(sim.State, Lessons.IntelOpened);
        Lessons.Check(sim);
        sim = Reload("lesson 8, the window opened");
        Lessons.Note(sim.State, Lessons.IntelSatellites);
        Lessons.Note(sim.State, Lessons.IntelBase + "novorossiysk");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 9, "lesson 8 ended in the loaded game");
        Assert.True(sim.Air.Prepare(Hornets(sim), "usn_fa-18a", "Strike", 4, "Hornet 1", launchWhenReady: true, out string refused) != null, refused);
        Lessons.Check(sim);
        sim = Reload("lesson 9, on the line");
        Assert.True(RunUntil(sim, () => sim.State.Flights.Any(f => f.SquadronId == Hornets(sim).Id), 6), "(airborne in the loaded game)");
        sim.Missions.StrikeBase(sim.State.Flights.First(f => f.SquadronId == Hornets(sim).Id), sim.State.Base("varna"));
        Assert.True(RunUntil(sim, () => StepOf(sim) == 10, 12), "lesson 9 ended in the loaded game");
        TaskForce charlie = Group(sim, "charlie");
        sim.Orders.Sortie(charlie);
        charlie.LeavingPortUntil = default;
        sim.Missions.Invade(charlie, sim.State.Base("varna"));
        Lessons.Check(sim);
        sim = Reload("lesson 10, on Invade");
        Group(sim, "charlie").Mission = null;
        Lessons.Check(sim);
        Ends(sim, "landing", "called", 11);
    }

    // --- Lessons 11 to 14 -----------------------------------------------------------------------------------------------------------------------

    private static TaskForce Bravo(CampaignSim sim) => Group(sim, "bravo");

    // (A battle ashore at Varna in the whole run: the 1985 snapshot lacks the US Marines' HMMWV TOW (PortAssaultTables' USMC mix) and the
    // engine's own ground weapons ("ground-gun", "ground-ssm", "ground-sam-<nm>"). This catalogue lends the HMMWV the M113's figures and gives
    // the ground weapons as the benchmarks do (BenchSpec): a test's stand-in, the shared snapshot untouched.)
    private sealed class AshoreCatalog : IUnitCatalog
    {
        private const string Hmmwv = "usa_car_hmmwv_tow", StandIn = "usa_apc_m113";
        private readonly IUnitCatalog _inner;

        public AshoreCatalog(IUnitCatalog inner) => _inner = inner;

        private static string Unit(string unitIni) => unitIni == Hmmwv ? StandIn : unitIni;
        public WeaponSpec Weapon(string ammo) => BenchSpec.Ground(ammo) ? BenchSpec.Of(_inner, ammo) : _inner.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public ShipSpec Ship(string unitIni) => _inner.Ship(Unit(unitIni));
        public string DisplayName(string unitIni) => unitIni == Hmmwv ? "HMMWV TOW" : _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(Unit(unitIni));
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => BenchSpec.Ground(ammo) ? ammo : _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => BenchSpec.Ground(ammo) ? BenchSpec.Of(_inner, ammo).Category : _inner.AmmoCategory(ammo);
    }

    private static SupplyLane IstanbulSinop(CampaignSim sim) => sim.Lanes.Network.Lanes.FirstOrDefault(l => l.SideId == Blue && l.FromId == "istanbul" && l.ToId == "sinop");

    // The Istanbul–Sinop lane's stretch nearest `at` (the MISSION panel's Cover a lane lists ours nearest first).
    private static LaneSegment Stretch(CampaignSim sim, GeoPoint at) => IstanbulSinop(sim).Segments.OrderBy(s => s.DistanceNm(at)).First();

    // The lessons and the clock on together for up to `hours`, every contact fought as the long run fights it (an insertion's run in played
    // with the team away), until `done`. A red aircraft armed or aloft is noted in `red`.
    private static bool PlayUntil(CampaignSim sim, Func<bool> done, double hours, List<BattlePlan> plans, List<string> red = null)
    {
        CampaignState state = sim.State;
        DateTime end = state.Now.AddHours(hours);
        while (state.Now < end && !done())
        {
            sim.Advance(state.Now.AddMinutes(10));
            if (state.PendingEngagement != null)
                Lessons.Note(state, Lessons.DeployPressed);
            if (state.PendingEngagement?.Insertion != null)
            {
                Lessons.Check(sim);
                RunIn(sim, teamAway: true);
            }
            Fight(sim, plans);
            Lessons.Check(sim);
            if (red != null && Lessons.Running(state) && (state.Flights.Any(f => f.SideId == Red) || state.PendingFlights.Any(p => state.Squadron(p.SquadronId)?.SideId == Red)))
                red.Add($"{state.Now:dd HH:mm}");
        }
        return done();
    }

    // Lesson 11 through the real simulation: Logistics read (its Sea lanes tab, then Istanbul on its Bases tab: another base does not count),
    // Bravo's Sortie from Sinop, then Cover a lane on the Istanbul–Sinop lane: lesson 12. Every stretch of that lane carries its own name (the
    // done test reads the mission's saved id); the escort level, Buy tonnage, airlifts and the bases' own orders stay shut; Bravo in port with no
    // mission as it begins (the last tick not true at the start).
    public static void LessonElevenCoversTheLaneWithBravo()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "supply");
        TaskForce bravo = Bravo(sim);
        LessonCard card = Lessons.Card(state);
        Assert.True(card.Title == "Supply" && card.Header == "LESSON 11 OF 14" && card.Bases.SequenceEqual(new[] { "sinop" }) && !bravo.AtSea && bravo.Mission == null,
                    $"its card, Sinop bracketed, Bravo in port ({card.Header})");
        SupplyLane lane = IstanbulSinop(sim);
        Assert.True(lane != null && lane.Segments.Count > 0 && lane.Segments.All(s => s.Id.StartsWith("blue/istanbul>sinop#", StringComparison.Ordinal))
                    && sim.Lanes.Network.Lanes.Count(l => l.SideId == Blue) == 1, $"one lane of ours, every stretch its own ({string.Join(", ", lane?.Segments.Select(s => s.Id) ?? new string[0])})");
        Assert.True(Lessons.Allows(state, "panel.convoys") && Lessons.Allows(state, $"sortie:{bravo.Id}") && Lessons.Allows(state, $"group:{bravo.Id}")
                    && Lessons.Allows(state, "order:coverlane:" + lane.Segments[0].Id) && !Lessons.Allows(state, "logistics.escort") && !Lessons.Allows(state, "logistics.tonnage")
                    && !Lessons.Allows(state, "logistics.airlift") && !Lessons.Allows(state, "base.orders:sinop") && !Lessons.Allows(state, "base.orders:istanbul")
                    && !Lessons.Allows(state, "panel.fronts") && !Lessons.Allows(state, "order:patrol"), "the lock: Logistics to read, Bravo and Cover a lane; its purchases and the bases' orders shut");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.Count == 0, "nothing ticked as it begins");
        Lessons.Note(state, Lessons.LogisticsOpened);
        Lessons.Check(sim);
        Lessons.Note(state, Lessons.LogisticsBase + "sinop");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), $"Logistics open, Sinop shown: one tick ({string.Join(",", state.Lesson.Ticked)})");
        Lessons.Note(state, Lessons.LogisticsBase + "istanbul");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1 }), "Istanbul's stock read: tick 2");
        sim.Orders.Sortie(bravo);
        bravo.LeavingPortUntil = default;
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0, 1, 2 }) && StepOf(sim) == 11, "Bravo at sea: tick 3");
        Assert.True(!RunUntil(sim, () => StepOf(sim) != 11, 1), "an hour at sea with no mission: still lesson 11");
        LaneSegment stretch = Stretch(sim, bravo.Position);
        Assert.True(sim.Missions.CoverLane(bravo, stretch.Id) == null, "(Cover a lane, the nearest stretch)");
        Assert.True(RunUntil(sim, () => StepOf(sim) == 12, 1) && Lessons.Card(state).Title == "The land war", "covering: lesson 12");
        RunUntil(sim, () => false, 6);
        Assert.True(bravo.Mission?.Kind == MissionKind.CoverLane && bravo.Mission.SegmentId == stretch.Id, "six hours on: Bravo still covers the lane");
        // (Varna taken in lesson 10: a second lane of ours, shorter, laid after it; the Istanbul–Sinop lane's stretches keep their own names.)
        CampaignSim varna = Start();
        varna.State.BaseOwner["varna"] = Blue;
        varna.Lanes.Rebuild();
        Assert.True(varna.Lanes.Network.Lanes.Count(l => l.SideId == Blue) == 2 && IstanbulSinop(varna).Segments.All(s => s.Id.StartsWith("blue/istanbul>sinop#", StringComparison.Ordinal)),
                    $"Varna ours: still its own stretches ({string.Join(", ", IstanbulSinop(varna).Segments.Select(s => s.Id))})");
    }

    // ((Bravo lost: the P-3C may do it, or skipped with a sentence) Bravo lost before lesson 11: her part skipped with its sentence,
    // the card's aside sends a P-3C of VP-11, and its Cover a lane ends the lesson; Bravo and VP-11 both lost: skipped once Logistics was read.
    public static void LessonElevenWithBravoLostTakesTheP3C()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        Bravo(sim).Ships.Clear();
        BeginAt(sim, "supply");
        Lessons.Check(sim);
        LessonCard card = Lessons.Card(state);
        Assert.True(StepOf(sim) == 11 && state.Lesson.Aside == "patrol" && card.Text.EndsWith(Step(sim, "supply").asides["patrol"])
                    && card.Skipped.Contains("Surface Group Bravo has been lost, so this part of the lesson is skipped."), $"Bravo lost: still lesson 11, the P-3C's aside ({state.Lesson.Aside})");
        LaunchOrion(sim);
        Assert.True(RunUntil(sim, () => state.Flights.Any(f => f.SquadronId == Orions(sim).Id), 6), "(the P-3C airborne)");
        Flight orion = state.Flights.First(f => f.SquadronId == Orions(sim).Id);
        Assert.True(sim.Missions.CoverLane(orion, Stretch(sim, orion.Position).Id) == null, "(the P-3C's Cover a lane)");
        Assert.True(RunUntil(sim, () => StepOf(sim) == 12, 1), "the P-3C covering: lesson 12");

        CampaignSim both = Start();
        Bravo(both).Ships.Clear();
        Orions(both).Airframes.Clear();
        BeginAt(both, "supply");
        Lessons.Check(both);
        Assert.True(StepOf(both) == 11, "both lost: it waits for Logistics to be read");
        Lessons.Note(both.State, Lessons.LogisticsOpened);
        Lessons.Note(both.State, Lessons.LogisticsBase + "istanbul");
        Lessons.Check(both);
        Assert.True(StepOf(both) == 12 && Lessons.Card(both.State).Skipped.Contains("VP-11 Detachment has been lost, so this part of the lesson is skipped."), "read: skipped with its sentence");
    }

    // Lesson 12 through the real simulation: an Air support order on Thrace under way as it begins (no offer: his only order), said on the card;
    // the Fronts window read; AIR OPS' list offers Thrace to VMFA-314's Strike F/A-18As, ASSIGN puts them on it: lesson 13; the squadron takes off
    // for the front by itself. No red aircraft in the air.
    public static void LessonTwelvePutsVmfa314OnThrace()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "land");
        AdmiraltyOrder order = state.AdmiraltyOrders.FirstOrDefault(o => o.Id == state.Lesson.AirSupportOrder);
        Assert.True(order != null && order.IsAirSupport && order.Status == OrderStatus.Active && order.SiteFrontId == "thrace" && state.AdmiraltyOrders.Count(o => o.SideId == Blue) == 1
                    && !state.AdmiraltyOrders.Any(o => o.Status == OrderStatus.Offered), $"Air support on Thrace under way, no offer ({state.Lesson.AirSupportRefused})");
        Lessons.Check(sim);
        LessonCard card = Lessons.Card(state);
        Assert.True(state.Lesson.Aside == "airSupport" && card.Text == $"{Step(sim, "land").text} {Step(sim, "land").asides["airSupport"]}" && card.Bases.SequenceEqual(new[] { "sinop_field" }),
                    $"its card says so, Sinop Airfield bracketed ({state.Lesson.Aside})");
        Squadron hornets = Hornets(sim);
        Assert.True(Lessons.Allows(state, "panel.fronts") && Lessons.Allows(state, $"frontsupport:{hornets.Id}") && !Lessons.Allows(state, $"rebase:{hornets.Id}")
                    && !Lessons.Allows(state, $"ready:{hornets.Id}") && !Lessons.Allows(state, "airops:yesilkoy"), "the lock: Fronts and VMFA-314's FRONT SUPPORT alone");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.Count == 0 && !state.FrontSupports.Any(), "nothing ticked or on a front as it begins");
        Lessons.Note(state, Lessons.FrontsOpened);
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), "the Fronts window read: tick 1");
        LoadoutSpec strike = sim.Catalog.Aircraft("usn_fa-18a").Loadouts.First(l => l.Name == "Strike");
        AircraftSpec spec = sim.Catalog.Aircraft("usn_fa-18a");
        FrontChoice thrace = sim.Supports.Choices(Blue, state.Position(state.Base("sinop_field")), spec.RangeNm(strike), spec.CruiseKnots, 4).FirstOrDefault(c => c.FrontId == "thrace");
        Assert.True(thrace != null && thrace.Can, $"AIR OPS' list: Thrace can be chosen ({thrace?.Order}, {thrace?.Nm:0} nm)");
        Assert.True(sim.Supports.Assign(hornets, "usn_fa-18a", "Strike", 4, "Hornet", "thrace") == null, "(ASSIGN)");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 13 && Lessons.Card(state).Title == "The yard", "on the front: lesson 13");
        var red = new List<string>();
        Assert.True(PlayUntil(sim, () => state.Flights.Any(f => f.SquadronId == hornets.Id && f.FrontSupportId != 0), 12, new List<BattlePlan>(), red),
                    "the squadron takes off for the front by itself");
        Assert.True(red.Count == 0, $"no red aircraft: {string.Join(", ", red.Take(3))}");
    }

    // Lesson 12's other ways: Varna taken in lesson 10 adds the Bulgaria sentence; VMFA-314 with no aircraft, or the order no longer running:
    // skipped once the Fronts window was read (its sentence, or "noOrder"), never before.
    public static void LessonTwelveEndsEveryWay()
    {
        CampaignSim taken = Start();
        taken.State.BaseOwner["varna"] = Blue;
        BeginAt(taken, "land");
        Lessons.Check(taken);
        Assert.True(taken.State.Lesson.Aside == "landed,airSupport" && Lessons.Card(taken.State).Text.Contains(Step(taken, "land").asides["landed"]), $"Varna ours: the Bulgaria sentence ({taken.State.Lesson.Aside})");

        CampaignSim lost = Start();
        Hornets(lost).Airframes.Clear();
        BeginAt(lost, "land");
        Lessons.Check(lost);
        Assert.True(StepOf(lost) == 12, "VMFA-314 lost: it waits for the Fronts window");
        Lessons.Note(lost.State, Lessons.FrontsOpened);
        Lessons.Check(lost);
        Assert.True(StepOf(lost) == 13 && Lessons.Card(lost.State).Skipped.Contains("VMFA-314 has been lost, so this part of the lesson is skipped.") && !lost.State.Lesson.Endings.ContainsKey("land"),
                    "read: skipped with its sentence");

        CampaignSim ended = Start();
        BeginAt(ended, "land");
        ended.State.AdmiraltyOrders.First(o => o.Id == ended.State.Lesson.AirSupportOrder).Status = OrderStatus.Lapsed;
        Lessons.Check(ended);
        Assert.True(StepOf(ended) == 12, "the order over: it waits for the Fronts window");
        Lessons.Note(ended.State, Lessons.FrontsOpened);
        Lessons.Check(ended);
        Ends(ended, "land", "noOrder", 13);
    }

    // ((The player must always be able to order) Lesson 13 begun with 0 points: the cheapest class of the Shipyard's Ships tab read from the
    // catalogue, his points raised to exactly its price and the card says so; no price changes; a dearer class refused for its points; ORDER
    // as the window gives it: lesson 14, his points spent; the order cancelled afterwards undoes nothing. With points enough, none released.
    public static void LessonThirteenOrdersAShipFromNoPoints()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        string Prices() => string.Join(",", state.Definition.catalogue.Where(e => e.side == Blue).Select(e => $"{e.unit}={sim.Shipyards.OrderCostOf(e)}"));
        string before = Prices();
        state.Points[Blue] = 0;
        BeginAt(sim, "yard");
        var (entry, price) = sim.Shipyards.CheapestShip(Blue);
        int lift = state.Definition.ground.lift.TryGetValue(entry?.unit ?? "", out int n) ? n : 0;
        Assert.True(entry != null && !entry.aircraft && !entry.ground && lift == 0 && price > 0, $"the cheapest of the Ships tab: {entry?.unit} at {price}");
        Assert.True(state.Definition.catalogue.Where(e => e.side == Blue && !e.aircraft && !e.ground && !state.Definition.ground.lift.ContainsKey(e.unit) && sim.Shipyards.Unlocked(e))
                        .All(e => sim.Shipyards.OrderCostOf(e, sim.Shipyards.BestLoadout(e)) >= price), "no Ships tab class cheaper");
        string name = sim.Shipyards.NameOf(entry);
        Assert.True(state.Lesson.YardClass == name && state.Lesson.YardPrice == price && state.Lesson.Released == price && state.PointsOf(Blue) == price && Prices() == before,
                    $"his points raised to exactly its price, no price changed ({state.PointsOf(Blue)} points, released {state.Lesson.Released})");
        LessonCard card = Lessons.Card(state);
        Assert.True(card.Text.Contains($"The cheapest ship you can order now is the {name} at {price} points.") && card.Text.Contains("24 hours at Istanbul or Sinop, 48 at a port like Varna")
                    && card.Text.EndsWith($"The staff releases {price} points for your first order.") && card.Tasks[1].Text.Contains(name) && card.Bases.SequenceEqual(new[] { "istanbul" }),
                    card.Text);
        Assert.True(Lessons.Allows(state, "panel.shipyard") && Lessons.Allows(state, "yard.order:ships") && !Lessons.Allows(state, "yard.order:aircraft")
                    && !Lessons.Allows(state, "yard.order:amphibious") && !Lessons.Allows(state, "yard.refit") && !Lessons.Allows(state, "yard.defence"), "the lock: the Shipyard and its Ships tab's ORDER");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.Count == 0, "nothing ticked as it begins");
        Lessons.Note(state, Lessons.ShipyardOpened);
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }), "the Shipyard open: tick 1");
        CatalogueEntry dear = state.Definition.catalogue.First(e => e.side == Blue && !e.aircraft && e != entry && sim.Shipyards.Unlocked(e) && sim.Shipyards.OrderCostOf(e) > price);
        Assert.True(sim.Shipyards.Order(dear, sim.Shipyards.BestLoadout(dear))?.StartsWith("Not enough points") == true && StepOf(sim) == 13, "a dearer class: not enough points");
        Assert.True(sim.Shipyards.Order(entry, sim.Shipyards.BestLoadout(entry)) == null, "(ORDER on the cheapest)");
        Assert.True(state.PointsOf(Blue) == 0, $"paid exactly what was released ({state.PointsOf(Blue)} left)");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 14 && Lessons.Card(state).Title == "Your war", "ordered: lesson 14");
        BuildOrder placed = state.BuildOrders.First(o => o.SideId == Blue);
        Assert.True(sim.Shipyards.Cancel(placed) == null, "(cancelled within the day)");
        RunUntil(sim, () => false, 1);
        Assert.True(StepOf(sim) == 14 && Prices() == before, "the cancel undoes nothing; no price changed");

        CampaignSim rich = Start();
        rich.State.Points[Blue] = 5000;
        BeginAt(rich, "yard");
        Assert.True(rich.State.Lesson.Released == 0 && rich.State.PointsOf(Blue) == 5000 && !Lessons.Card(rich.State).Text.Contains("releases"), "points enough: none released, no sentence");
    }

    // Lesson 14, then the last page and Free play: Victory opened and its war-will page read end the lessons; the last page names what wakes;
    // Free play lifts the hold (both fronts opened with their surprise), clears the offers' hold, unlocks everything, lets the Soviet aircraft fly,
    // and closes the card.
    public static void LessonFourteenThenFreePlayWakesTheWar()
    {
        CampaignSim sim = Start();
        CampaignState state = sim.State;
        BeginAt(sim, "war");
        Assert.True(Lessons.Allows(state, "panel.victory") && !Lessons.Allows(state, "clock.fastforward"), "the lock: Victory; fast-forward still shut");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.Count == 0, "nothing ticked as it begins");
        Lessons.Note(state, Lessons.VictoryOpened);
        Lessons.Check(sim);
        Assert.True(state.Lesson.Ticked.SequenceEqual(new[] { 0 }) && StepOf(sim) == 14, "Victory open: tick 1");
        Lessons.Note(state, Lessons.WarWillRead);
        Lessons.Check(sim);
        LessonCard card = Lessons.Card(state);
        Assert.True(Lessons.OnLastPage(state) && card.LastPage && card.Header == "ALL 14 LESSONS DONE" && card.Button == "Free play", $"the last page ({card.Header})");
        foreach (string said in new[] { "both its fronts attack at once", "within about three days", "aircraft fly again", "the Admiralty starts making offers", "FAST-FORWARD opens" })
            Assert.True(card.Text.Contains(said, StringComparison.OrdinalIgnoreCase), $"the last page says: {said}");
        state.OffersHeld = true;
        string lifted = Lessons.Finish(state, sim.Fronts);
        Assert.True(lifted.Contains("Thrace") && lifted.Contains("Caucasus") && state.Hold == EnemyHold.Lifted && !state.OffersHeld && !sim.Admiralty.HoldsOffers, $"lifted, the offers free: {lifted}");
        Assert.True(!Lessons.Running(state) && Lessons.Card(state) == null && !Lessons.Grounds(state, Red)
                    && new[] { "clock.fastforward", "yard.order:aircraft", "logistics.escort", "panel.messages", "base.orders:sinop" }.All(k => Lessons.Allows(state, k)), "nothing locked, the card gone");
        Squadron mig = state.Squadrons.First(s => s.SideId == Red && s.Airframes.Any());
        string type = mig.Airframes[0].UnitIni;
        Assert.True(sim.Air.Prepare(mig, type, sim.Catalog.Aircraft(type).Loadouts[0].Name, 2, "Test", true, out string why) != null || why != AirOperations.GroundedText,
                    $"a Soviet squadron may arm again ({why})");
    }

    // A save and load in the middle of each of lessons 11 to 14, played on from the loaded game: 11 with Bravo at sea, 12 with its order under way
    // and the window read, 13 with its points released (not twice), 14 with Victory open, and the last page; Free play in the loaded game.
    public static void LessonsElevenToFourteenCrossASave()
    {
        CampaignSim sim = Start();
        CampaignSim Reload(string where)
        {
            CampaignState state = sim.State;
            CampaignState loaded = Loaded(Saved(state), state.Definition);
            Assert.True(loaded.Lesson != null && Print(loaded.Lesson) == Print(state.Lesson), $"{where}: kept\n  {Print(state.Lesson)}\n  {Print(loaded.Lesson)}");
            var again = new CampaignSim(loaded, sim.Nav, sim.Catalog);
            again.Weather.Sample = (p, utc) => default;
            Lessons.Check(again);
            Assert.True(Print(loaded.Lesson) == Print(state.Lesson) && loaded.PointsOf(Blue) == state.PointsOf(Blue), $"{where}: the loaded game's first check changes nothing\n  {Print(state.Lesson)}\n  {Print(loaded.Lesson)}");
            return again;
        }
        BeginAt(sim, "supply");
        Lessons.Note(sim.State, Lessons.LogisticsOpened);
        sim.Orders.Sortie(Bravo(sim));
        Bravo(sim).LeavingPortUntil = default;
        Lessons.Check(sim);
        sim = Reload("lesson 11, Bravo at sea");
        Lessons.Note(sim.State, Lessons.LogisticsBase + "istanbul");
        Assert.True(sim.Missions.CoverLane(Bravo(sim), Stretch(sim, Bravo(sim).Position).Id) == null, "(Cover a lane in the loaded game)");
        Assert.True(RunUntil(sim, () => StepOf(sim) == 12, 1), "lesson 11 ended in the loaded game");
        int order = sim.State.Lesson.AirSupportOrder;
        Lessons.Note(sim.State, Lessons.FrontsOpened);
        Lessons.Check(sim);
        sim = Reload("lesson 12, the order under way, the window read");
        Assert.True(sim.State.Lesson.AirSupportOrder == order && order != 0 && sim.State.AdmiraltyOrders.Count(o => o.IsAirSupport) == 1, "lesson 12: the same order, none raised again");
        sim.State.Points[Blue] = 0;
        Assert.True(sim.Supports.Assign(Hornets(sim), "usn_fa-18a", "Strike", 4, "Hornet", "thrace") == null, "(ASSIGN in the loaded game)");
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 13 && sim.State.Lesson.Released > 0, "lesson 12 ended, lesson 13's points released");
        sim = Reload("lesson 13, the points released");
        var (entry, price) = sim.Shipyards.CheapestShip(Blue);
        Assert.True(sim.State.PointsOf(Blue) == price, $"released once: {sim.State.PointsOf(Blue)} for {price}");
        Assert.True(sim.Shipyards.Order(entry, sim.Shipyards.BestLoadout(entry)) == null, "(ORDER in the loaded game)");
        Lessons.Check(sim);
        Lessons.Note(sim.State, Lessons.VictoryOpened);
        Lessons.Check(sim);
        sim = Reload("lesson 14, Victory open");
        Lessons.Note(sim.State, Lessons.WarWillRead);
        Lessons.Check(sim);
        sim = Reload("the last page");
        Assert.True(Lessons.OnLastPage(sim.State), "the last page in the loaded game");
        Lessons.Finish(sim.State, sim.Fronts);
        Assert.True(!Lessons.Running(sim.State) && sim.State.Hold == EnemyHold.Lifted, "Free play in the loaded game");
    }

    // ((The whole run 1 to 14 in one test, ending with Free play) The fourteen lessons played in one game through the real simulation,
    // as the player does them, each contact fought as the long run fights it: every lesson ends whatever the earlier ones left, no red aircraft
    // arms or flies, and Free play leaves the hold lifted, nothing locked, the Soviet aircraft free to fly, the Admiralty free to offer, no card.
    public static void TheWholeRunFromOneToFreePlay()
    {
        CampaignSim sim = Start(new AshoreCatalog(RatingsTests.CatalogOf(1985)));
        CampaignState state = sim.State;
        var plans = new List<BattlePlan>();
        var red = new List<string>();
        ThroughLessonFour(sim);
        // 5 Search: a P-3C over the ring; 6 First battle: the contact fought.
        LaunchOrion(sim);
        Assert.True(PlayUntil(sim, () => state.Flights.Any(f => f.SquadronId == Orions(sim).Id) || StepOf(sim) > 5, 6, plans, red), "(5: the P-3C airborne)");
        if (state.Flights.FirstOrDefault(f => f.SquadronId == Orions(sim).Id) is Flight orion)
            sim.Missions.Search(orion, MarkOf(sim, "search"), Missions.AreaNm);
        Assert.True(PlayUntil(sim, () => StepOf(sim) >= 7, 48, plans, red), $"5 and 6: the pair found and fought (lesson {StepOf(sim)})");
        // 7 Special forces: ACCEPT, Submarine Patrol East (at sea since the start, where she was put) into the red ring, the run in.
        if (Lessons.InsertionOrder(state) is AdmiraltyOrder seal && seal.Status == OrderStatus.Offered)
        {
            sim.Admiralty.Accept(seal);
            TaskForce east = Group(sim, "east");
            Assert.True(east.AtSea && GeoPoint.DistanceNm(east.Position, new GeoPoint(43.53, 36.70)) < 0.01, $"7: she waited where she started through lessons 1 to 6 ({east.Position.Lat:0.##} N {east.Position.Lon:0.##} E)");
            sim.Missions.Course(east, seal.SealRing, append: false);
        }
        Assert.True(PlayUntil(sim, () => StepOf(sim) >= 8, 24 * 5, plans, red), $"7: the order over ({state.Lesson.Endings.GetValueOrDefault("seal")})");
        // 8 Intelligence.
        foreach (string note in new[] { Lessons.IntelOpened, Lessons.IntelSatellites, Lessons.IntelBase + "novorossiysk" })
            Lessons.Note(state, note);
        Lessons.Check(sim);
        Assert.True(StepOf(sim) == 9, "8: Novorossiysk picked");
        // 9 Air strike on Varna.
        Assert.True(sim.Air.Prepare(Hornets(sim), "usn_fa-18a", "Strike", 4, "Hornet 1", launchWhenReady: true, out string refused) != null, refused);
        Assert.True(PlayUntil(sim, () => state.Flights.Any(f => f.SquadronId == Hornets(sim).Id) || StepOf(sim) > 9, 6, plans, red), "(9: airborne)");
        if (state.Flights.FirstOrDefault(f => f.SquadronId == Hornets(sim).Id) is Flight hornet)
            sim.Missions.StrikeBase(hornet, state.Base("varna"));
        Assert.True(PlayUntil(sim, () => StepOf(sim) >= 10, 24, plans, red), $"9: the strike over ({state.Lesson.Endings.GetValueOrDefault("strike")})");
        // 10 The landing: Charlie out of Istanbul on Invade Varna, Alpha covering.
        TaskForce charlie = Group(sim, "charlie");
        if (charlie != null && charlie.Ships.Count > 0)
        {
            if (!charlie.AtSea)
                sim.Orders.Sortie(charlie);
            charlie.LeavingPortUntil = default;
            sim.Missions.Invade(charlie, state.Base("varna"));
            if (Group(sim, "alpha") is TaskForce alpha && alpha.Ships.Count > 0 && alpha.AtSea)
                sim.Missions.CoverLanding(alpha, charlie);
        }
        Assert.True(PlayUntil(sim, () => StepOf(sim) >= 11, 24 * 3, plans, red), $"10: the landing over ({state.Lesson.Endings.GetValueOrDefault("landing")})");
        // 11 Supply.
        Lessons.Note(state, Lessons.LogisticsOpened);
        Lessons.Note(state, Lessons.LogisticsBase + "istanbul");
        TaskForce bravo = Bravo(sim);
        if (bravo != null && bravo.Ships.Count > 0)
        {
            if (!bravo.AtSea)
                sim.Orders.Sortie(bravo);
            bravo.LeavingPortUntil = default;
            Assert.True(sim.Missions.CoverLane(bravo, Stretch(sim, bravo.Position).Id) == null, "(11: Cover a lane)");
        }
        Assert.True(PlayUntil(sim, () => StepOf(sim) >= 12, 6, plans, red), "11: the lane covered");
        // 12 The land war.
        Lessons.Note(state, Lessons.FrontsOpened);
        if (Hornets(sim).Airframes.Count > 0)
            Assert.True(sim.Supports.Assign(Hornets(sim), "usn_fa-18a", "Strike", Math.Min(4, Hornets(sim).Airframes.Count), "Hornet", "thrace") == null, "(12: ASSIGN)");
        Assert.True(PlayUntil(sim, () => StepOf(sim) >= 13, 1, plans, red), "12: a squadron on the front");
        // 13 The yard, whatever his points.
        Lessons.Note(state, Lessons.ShipyardOpened);
        var (entry, _) = sim.Shipyards.CheapestShip(Blue);
        Assert.True(entry != null && sim.Shipyards.Order(entry, sim.Shipyards.BestLoadout(entry)) == null, $"(13: ORDER, {state.PointsOf(Blue)} points)");
        Assert.True(PlayUntil(sim, () => StepOf(sim) >= 14, 1, plans, red), "13: ordered");
        // 14 Your war, then Free play.
        Lessons.Note(state, Lessons.VictoryOpened);
        Lessons.Note(state, Lessons.WarWillRead);
        Lessons.Check(sim);
        Assert.True(Lessons.OnLastPage(state) && state.Lesson.Endings.Count >= 1, $"14: the last page ({string.Join(", ", state.Lesson.Endings.Select(e => $"{e.Key}={e.Value}"))})");
        Assert.True(red.Count == 0, $"no red aircraft armed or aloft through the lessons: {string.Join(", ", red.Take(5))}");
        Lessons.Finish(state, sim.Fronts);
        Assert.True(state.Hold == EnemyHold.Lifted && !Lessons.Running(state) && Lessons.Card(state) == null && !Lessons.Grounds(state, Red) && !sim.Admiralty.HoldsOffers
                    && new[] { "clock.fastforward", "panel.economy", "yard.order:aircraft", "logistics.tonnage", "admiralty.plan" }.All(k => Lessons.Allows(state, k)),
                    "Free play: the hold lifted, nothing locked, Soviet aircraft free, offers free, the card closed");
    }

    // ((An older tutorial save from the middle of lessons 1-6 loads and runs on into lesson 7) A save made in lesson 5 by the build of
    // lessons 1 to 6 (none of the fields 7 to 14 added to the lesson state): loaded, the lessons go on from lesson 5, and the pair found and fought
    // lead into lesson 7 with its order raised and offered.
    public static void AnOlderSaveFromLessonFiveRunsOnIntoLessonSeven()
    {
        CampaignSim sim = Start();
        ThroughLessonFour(sim);
        LaunchOrion(sim);
        Lessons.Check(sim);
        JObject json = JObject.Parse(Saved(sim.State));
        var lesson = (JObject)json["State"]["Lesson"];
        int removed = 0;
        foreach (string field in new[] { "InsertionOrder", "InsertionRefused", "Aside", "AircraftAtStart", "AirSupportOrder", "AirSupportRefused", "YardClass", "YardPrice", "Released", "YardRead" })
            if (lesson.Property(field) is JProperty p)
            {
                p.Remove();
                removed++;
            }
        Assert.True(removed >= 6, $"(the newer fields taken out: {removed})");
        CampaignState older = Loaded(json.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition);
        var again = new CampaignSim(older, sim.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        Assert.True(older.Lesson.Step == 5 && Lessons.Running(older) && older.Lesson.ScriptedGroup != 0 && older.Lesson.InsertionOrder == 0 && older.Lesson.YardClass == null, "loaded in lesson 5");
        var plans = new List<BattlePlan>();
        Assert.True(PlayUntil(again, () => older.Flights.Any(f => f.SquadronId == Orions(again).Id), 6, plans), "(the P-3C airborne)");
        again.Missions.Search(older.Flights.First(f => f.SquadronId == Orions(again).Id), MarkOf(again, "search"), Missions.AreaNm);
        Assert.True(PlayUntil(again, () => older.Lesson.Step >= 7, 48, plans), $"played on into lesson 7 (lesson {older.Lesson.Step})");
        Assert.True(Lessons.Card(older).Title == "Special forces" && Lessons.InsertionOrder(older)?.Status == OrderStatus.Offered, "lesson 7's card, its order raised and offered");
    }
}
