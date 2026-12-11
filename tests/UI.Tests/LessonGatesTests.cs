using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.AirBase;
using DynamicCampaignMod.UI.Base;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Strategy;
using DynamicCampaignMod.UI.Tutorial;
using Noesis;
using Path = System.IO.Path;

// ((Tutorial lessons, the lock in the UI: locked by default; a locked click is refused with
// one line that names the lesson that opens it and repeats the task; locked order entries listed grey with that line; nothing hidden;
// fast-forward locked through all lessons, the never-locked list) Over the real Black Sea tutorial: every key the screen asks (LessonGates.Keys)
// passes with no lesson state, after Free play and in another campaign; in lessons 1 to 6 each refuses with its lesson's line until opened and
// fast-forward never opens; an orders list greyed entry by entry with "Opens in lesson n, <title>.", a click refused; the real AIR OPS lists
// only the loadout lesson 5 names and launches VP-11 only from lesson 5 (both ways of launching); the real base window's Sortie refused until
// lesson 3 and only for Alpha, with the line in its message; the purchases refused; and the never-locked screens (the contact flow, saves, the
// pause menu, the battle report and papers, the clock's driver, selecting) never ask the lock at all.
internal static class LessonGatesTests
{
    private const string Tutorial = "black_sea_1985_tutorial";

    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => _image;
        public ImageSource Flag(string nation) => _image;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private sealed class Faces : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Portrait(string file) => _image;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => _image;
        public ImageSource Flag(string nation) => _image;
        public ImageSource Profile(string unitIni) => _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
    }

    private static CampaignDefinition _tutorial;
    private static NavGrid _nav;
    private static CampaignDefinition Definition => _tutorial ??= CampaignDefinition.Load(TestPaths.Campaign(Tutorial));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Definition.bounds, TestPaths.Heightmap).Carve(Definition.straits), Definition.bounds);

    private static CampaignSim NewSim()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Definition, catalog, new StartOptions { PlayerSideId = "blue", NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        Assert.True(Lessons.Running(sim.State) && sim.State.Lesson.Step == 1, "(the tutorial's lessons run from lesson 1)");
        return sim;
    }

    private static void Starts(string actual, string expected, string what) =>
        Assert.True(actual != null && actual.StartsWith(expected, StringComparison.Ordinal), $"{what}: \"{actual}\"");

    // Every key the screen asks passes with no lesson state, after Free play, and in East Asia: each gate as before the lessons existed.
    public static void EveryGatePassesWithoutLessons()
    {
        CampaignSim older = NewSim();
        older.State.Lesson = null;
        CampaignSim done = NewSim();
        Lessons.Finish(done.State, done.Fronts);
        var catalog = SnapshotCatalog.Load(1985);
        CampaignState east = StateFactory.Create(CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")), catalog, new StartOptions { NewRules = true });
        foreach ((string where, CampaignState state) in new[] { ("no lesson state", older.State), ("after Free play", done.State), ("East Asia", east) })
        {
            List<string> keys = LessonGates.Keys(state).ToList();
            Assert.True(keys.Count > 40, $"{where}: {keys.Count} keys walked");
            foreach (string key in keys)
                Assert.True(LessonGates.Refused(state, key) == null && Lessons.Allows(state, key), $"{where}: {key} passes");
            List<OrderEntry> list = Orders();
            LessonGates.Grey(state, list);
            Assert.True(All(list).Zip(All(Orders())).All(p => p.First.Enabled && p.First.Tip == p.Second.Tip), $"{where}: no entry greyed, its tip its own");
            Assert.True(All(list).All(e => LessonGates.OrderRefused(state, e) == null), $"{where}: no order refused");
            Assert.True(LessonGates.Lists(state, "usn_p-3c", "AntiShip") && LessonGates.Lists(state, "usn_fa-18a", "Strike") && LessonGates.Lists(state, "usn_fa-18a", "AirToAir"),
                        $"{where}: every loadout listed");
        }
    }

    // ((Campaign editor 1.1, P2a fix) The keys the editor's host serves (LessonGateKeys.Fixed, GET /api/vocab) are the ones the screen
    // asks by name: each served key is asked, and each key asked by name alone (no prefix of LessonGateKeys.Prefixes) is served.
    public static void TheServedGateKeysAreTheScreens()
    {
        CampaignState state = NewSim().State;
        List<string> asked = LessonGates.Keys(state).ToList(), served = LessonGateKeys.Fixed().ToList();
        Assert.True(served.All(asked.Contains), $"served, not asked: {string.Join(", ", served.Where(k => !asked.Contains(k)))}");
        var byName = asked.Where(k => !LessonGateKeys.Prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToList();
        Assert.True(byName.All(served.Contains), $"asked by name, not served: {string.Join(", ", byName.Where(k => !served.Contains(k)))}");
    }

    // In each of lessons 1 to 6 (and on the last page) the keys lessons 1-6 do not open refuse with their line, fast-forward among them; a key a
    // lesson opens refuses before it and passes from it on; the never-locked keys always pass and are never among the keys asked.
    public static void TheGatesRefuseUntilTheirLesson()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        foreach (string free in Lessons.NeverLocked)
            Assert.True(!LessonGates.Keys(state).Contains(free), $"{free}: never asked");
        // ((Tutorial) WEATHER and the map tools flyout (LAYERS, INTEL, DRAW) open from lesson 1.)
        var opens = new (string Key, int Lesson)[] { (LessonGates.Weather, 1), (LessonGates.Tools, 1), ("clock", 2), (LessonGates.Course, 4), (LessonGates.Waypoint, 4),
            (LessonGates.AirOps("sinop_field"), 5), (LessonGates.Mission, 5), (LessonGates.Order("search"), 5) };
        // ((Lessons 7 to 10) Intelligence opens in lesson 8 now: among the opened; lessons 1 to 6 walked here, 7 to 10 in their own tests.)
        // (Options, the Guide, the Encyclopedia and Messages never locked: Lessons.NeverLocked, walked below.)
        // (The Formation Manager shut until Free play: TheFormationManagerWaitsForFreePlay.)
        string[] shut = { LessonGates.FastForward, LessonGates.Forces, LessonGates.Career, LessonGates.YardOrder, LessonGates.Refit, LessonGates.Defence, LessonGates.AirOps("yesilkoy"),
            Lessons.BaseOrders + ":istanbul", LessonGates.Order("strike"), LessonGates.Order("invade"), LessonGates.Fly, LessonGates.Rtb, LessonGates.LandAt,
            LessonGates.AdmiraltyCommand, LessonGates.AdmiraltyPlan, LessonGates.Terms };
        for (int step = 1; step <= 6; step++)
        {
            state.Lesson.Step = step;
            foreach (string panel in LessonGates.Panels)
                Assert.True(LessonGates.Refused(state, LessonGates.Panel(panel)) != null, $"lesson {step}: the {panel} panel shut");
            foreach (string key in shut)
                Assert.True(LessonGates.Refused(state, key)?.Contains(" when the lessons end. Now: ") == true, $"lesson {step}: {key} shut ({LessonGates.Refused(state, key)})");
            foreach (var (key, lesson) in opens)
                Assert.True((LessonGates.Refused(state, key) == null) == (step >= lesson), $"lesson {step}: {key} {(step >= lesson ? "open" : "shut")}");
            foreach (string free in Lessons.NeverLocked)
                Assert.True(LessonGates.Refused(state, free) == null, $"lesson {step}: {free} never locked");
        }
        state.Lesson.Step = 1;
        Assert.True(LessonGates.Refused(state, LessonGates.FastForward)
                    == "FAST-FORWARD opens when the lessons end. Now: read the situation report and press UNDERSTOOD.", LessonGates.Refused(state, LessonGates.FastForward));
        // (("The Shipyard opens in lesson 11") A window by its name, with its article.)
        Starts(LessonGates.Refused(state, LessonGates.Panel("shipyard")), "The Shipyard opens in lesson 13, The yard. Now: ", "the Shipyard in lesson 1");
        Starts(LessonGates.Refused(state, LessonGates.Panel("convoys")), "Logistics opens in lesson 11, Supply.", "Logistics in lesson 1");
        Starts(LessonGates.Refused(state, LessonGates.Panel("economy")), "The Economy opens when the lessons end.", "the Economy in lesson 1");
        Starts(LessonGates.Refused(state, LessonGates.Mission), "The MISSION panel opens in lesson 5, Search.", "MISSION in lesson 1");
        Starts(LessonGates.Refused(state, LessonGates.Intel), "Intelligence opens in lesson 8, Intelligence.", "INTEL in lesson 1");
    }

    // A hand-made orders list (a course, Search with its sizes, Keep relieved, RTB): lesson 4 leaves the course lit and greys the rest with
    // their lesson's line, a click on a grey one refused with the entry's name; lesson 5 lights Search, its sizes and the tick; RTB stays grey.
    public static void AnOrdersListIsGreyedEntryByEntry()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.Lesson.Step = 4;
        List<OrderEntry> list = Orders();
        LessonGates.Grey(state, list);
        OrderEntry course = list[0], search = list[1], keep = list[2], rtb = list[3];
        Assert.True(course.Enabled && course.Tip == "Sail there.", "lesson 4: the course lit, its own tip");
        Assert.True(!search.Enabled && search.Tip == "Opens in lesson 5, Search." && search.Children.All(c => !c.Enabled && c.Tip == "Opens in lesson 5, Search."),
                    $"lesson 4: Search and its sizes grey ({search.Tip})");
        Assert.True(!keep.Enabled && keep.Tip == "Opens in lesson 5, Search.", "lesson 4: Keep relieved grey");
        Assert.True(!rtb.Enabled && rtb.Tip == "Opens when the lessons end.", "lesson 4: RTB grey");
        Starts(LessonGates.OrderRefused(state, search.Children[0]), "80 nm across opens in lesson 5, Search. Now: ", "a grey size clicked");
        Assert.True(LessonGates.OrderRefused(state, course) == null, "the course given");
        state.Lesson.Step = 5;
        list = Orders();
        LessonGates.Grey(state, list);
        Assert.True(list[1].Enabled && list[1].Children.All(c => c.Enabled) && list[2].Enabled && !list[3].Enabled, "lesson 5: Search, its sizes and the tick lit; RTB grey");
        // (The right-click menu's "Open MISSION panel": grey in lesson 4, lit with the MISSION button in lesson 5.)
        OrderEntry Panel() => new OrderEntry { Key = LessonGates.MissionPanelEntry, Header = "Open MISSION panel", Order = () => null };
        state.Lesson.Step = 4;
        var panel = new List<OrderEntry> { Panel() };
        LessonGates.Grey(state, panel);
        Assert.True(!panel[0].Enabled, "lesson 4: Open MISSION panel grey");
        state.Lesson.Step = 5;
        panel = new List<OrderEntry> { Panel() };
        LessonGates.Grey(state, panel);
        Assert.True(panel[0].Enabled, $"lesson 5: Open MISSION panel lit with the MISSION button ({panel[0].Tip})");
    }

    // The real AIR OPS at Sinop: before lesson 5 VP-11 does not launch (LAUNCH, READY, and a flight line's own Launch), the message its lesson's
    // line; from lesson 5 only the AntiShip loadout is listed and LAUNCH sends one P-3C.
    public static void AirOpsLaunchesOnlyWhatTheLessonOpened()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseDefinition field = state.Base("sinop_field");
        Squadron orions = state.Squadron(Lessons.IdOf(state, "vp11"));
        string type = orions.Airframes.First().UnitIni;
        state.Lesson.Step = 4;
        var model = new AirOpsViewModel(sim, new Pictures(), field, type, m => { });
        model.Refresh();
        Assert.True(model.Loadouts.Count > 1, $"lesson 4: no loadout named, all listed ({model.Loadouts.Count})");
        int pending = state.PendingFlights.Count, flights = state.Flights.Count;
        model.LaunchCommand.Execute(null);
        Starts(model.Message, "Launching from VP-11 Detachment opens in lesson 5, Search. Now: ", "lesson 4: LAUNCH");
        model.ReadyCommand.Execute(null);
        Starts(model.Message, "READY for VP-11 Detachment opens in lesson 5, Search.", "lesson 4: READY");
        Assert.True(state.PendingFlights.Count == pending && state.Flights.Count == flights, "lesson 4: nothing armed or launched");
        state.Lesson.Step = 5;
        model.Refresh();
        Assert.True(model.Loadouts.Count == 1 && model.Loadouts[0].Name == "AntiShip", $"lesson 5: only AntiShip listed ({string.Join(", ", model.Loadouts.Select(l => l.Name))})");
        model.ReadyCommand.Execute(null);
        PendingFlight armed = state.PendingFlights.LastOrDefault(p => p.SquadronId == orions.Id);
        Assert.True(armed != null, $"lesson 5: READY arms one ({model.Message})");
        // (A flight line's own Launch: refused while its lesson is not open, as LAUNCH.)
        state.Lesson.Step = 4;
        model.Refresh();
        model.FlightLine.First(r => r.PendingId == armed.Id).LaunchCommand.Execute(null);
        Starts(model.Message, "Launching from VP-11 Detachment opens in lesson 5, Search.", "lesson 4: a flight line's Launch");
        Assert.True(!armed.LaunchWhenReady, "lesson 4: it stays on the line");
        state.Lesson.Step = 5;
        model.Refresh();
        model.FlightLine.First(r => r.PendingId == armed.Id).LaunchCommand.Execute(null);
        Assert.True(armed.LaunchWhenReady || state.Flights.Any(f => f.SquadronId == orions.Id), $"lesson 5: launched ({model.Message})");
    }

    // The real base window at Istanbul: Sortie refused in lessons 1-2 with lesson 3's line in the window's message, Alpha sorties in lesson 3,
    // Landing Group Charlie stays in with its own line; a new group (an order at the base) refused.
    public static void TheBaseWindowSortiesOnlyAlphaFromLessonThree()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseDefinition port = state.Base("istanbul");
        var sortied = new List<TaskForce>();
        var model = new BaseScreenViewModel(sim, port, new Pictures(), new Faces(), sortied.Add, t => { }, t => { }, (b, a) => { });
        model.Refresh();
        TaskForce alpha = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "alpha"));
        TaskForce charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie");
        model.TaskForces.First(g => g.TaskForce == alpha).SortieCommand.Execute(null);
        Starts(model.Message, "Sortie for Surface Group Alpha opens in lesson 3, Your ships. Now: ", "lesson 1: Alpha's Sortie");
        Assert.True(!alpha.AtSea && sortied.Count == 0, "lesson 1: Alpha in port");
        state.Lesson.Step = 3;
        model.TaskForces.First(g => g.TaskForce == charlie).SortieCommand.Execute(null);
        Starts(model.Message, "Sortie for Landing Group Charlie opens in lesson 10, The landing.", "lesson 3: Charlie's Sortie");
        model.TaskForces.First(g => g.TaskForce == alpha).SortieCommand.Execute(null);
        Assert.True(sortied.Contains(alpha) || alpha.SailWhenCalm, $"lesson 3: Alpha sorties ({model.Message})");
        model.FormCommand.Execute(null);
        Assert.True(model.Message == "Tick the ships for the new task force first.", $"(nothing ticked: {model.Message})");
    }

    // The purchases: the Shipyard's ORDER, a refit and a base defence refused in every lesson 1-6 with their line, open after Free play.
    public static void PurchasesStayRefusedInLessonsOneToSix()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        for (int step = 1; step <= 6; step++)
        {
            state.Lesson.Step = step;
            Starts(LessonGates.Refused(state, LessonGates.YardOrder), "Ordering new ships and aircraft opens when the lessons end.", $"lesson {step}: the yard's ORDER");
            Starts(LessonGates.Refused(state, LessonGates.Refit), "A refit opens when the lessons end.", $"lesson {step}: a refit");
            Starts(LessonGates.Refused(state, LessonGates.Defence), "Buying a base defence opens when the lessons end.", $"lesson {step}: a defence");
        }
        Lessons.Finish(state, sim.Fronts);
        Assert.True(new[] { LessonGates.YardOrder, LessonGates.Refit, LessonGates.Defence }.All(k => LessonGates.Refused(state, k) == null), "after Free play: open");
    }

    // ((Tutorial fixes: weather could not be opened but ships could be refitted) The real Refits tab at
    // Istanbul with the Merrill's weapons changed: in every lesson and on the last page the card shows what the refit would cost, REFIT is grey
    // with "Opens when the lessons end." under it and as its tip (as the Defences tab's rows), and a press orders nothing; after Free play the
    // same card, the change kept, has REFIT lit, and the press orders it. (Before: REFIT stood lit with its price and only the press was refused.)
    public static void ARefitIsGreyWithItsLineUntilTheLessonsEnd()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseRefitsViewModelTests.GivePools(sim);
        string side = state.PlayerSideId;
        state.Points[side] = 500;
        state.Ranks[side] = 3;
        foreach (string supply in new[] { "SurfaceToAir", "AntiShip", "LandAttack", "Torpedo", "AntiSubmarine" })
            state.StockOf("istanbul").Add(supply, 1000);
        Hull merrill = state.TaskForces.SelectMany(t => t.Ships).Single(h => h.Name == "Merrill DD-976");
        var model = new BaseScreenViewModel(sim, state.Base("istanbul"), new Pictures(), new Faces(), t => { }, t => { }, t => { }, (b, a) => { });
        model.Refresh();
        model.Tabs.Choose(model.RefitsTab);
        model.Refresh();
        BaseRefitsPanel panel = model.Refits;
        Assert.True(model.RefitsTab.Chosen && panel.Available, "(Istanbul is a fleet base: the Refits tab is there)");
        panel.Groups.SelectMany(g => g.Rows).Single(r => r.Name == merrill.Name).SelectCommand.Execute(null);
        Assert.True(panel.Editor.SetRounds("Box", BaseRefitsViewModelTests.Tlam, 0) && panel.Editor.SetRounds("Box", BaseRefitsViewModelTests.Tasm, 8), $"(her Tomahawks swapped: {panel.Editor.Status})");
        int count = state.Definition.lessons.steps.Count;
        for (int step = 1; step <= count + 1; step++)
        {
            state.Lesson.Step = step;
            model.Refresh();
            string at = step > count ? "the last page" : $"lesson {step}";
            Assert.True(panel.CardVisibility == Visibility.Visible && panel.RefitText == "REFIT · 4 pts", $"{at}: the card shows what it would cost ({panel.RefitText})");
            Assert.True(!panel.CanRefit && panel.RefitWhy == "Opens when the lessons end." && panel.RefitWhyVisibility == Visibility.Visible && panel.RefitTip == "Opens when the lessons end.",
                        $"{at}: REFIT grey with the lessons' line ({panel.RefitWhy})");
            panel.RefitCommand.Execute(null);
            Assert.True(merrill.RefitTo == null && state.PointsOf(side) == 500, $"{at}: a press orders nothing");
        }
        Lessons.Finish(state, sim.Fronts);
        model.Refresh();
        Assert.True(panel.CanRefit && panel.RefitWhy == "" && panel.RefitText == "REFIT · 4 pts"
                    && panel.Editor.Groups.SelectMany(g => g.Rows).Single(r => r.Weapon == BaseRefitsViewModelTests.Tasm).Rounds == "8", $"after Free play: REFIT lit, the change kept ({panel.RefitWhy})");
        panel.RefitCommand.Execute(null);
        Assert.True(merrill.RefitTo != null && state.PointsOf(side) == 496, $"after Free play: ordered ({panel.Message})");
    }

    // ((Tutorial fixes: the base window's "moving ships" stays refused, one by one) Moving ships between two groups in
    // port is an order at the base, as a new group is ("base.orders:<id>", opened by no lesson). In lesson 10 Surface Group Alpha and Landing
    // Group Charlie are both opened and both at Istanbul: the move went through. Refused now with the base's line, the ship where she was;
    // after Free play it moves her.
    public static void MovingShipsInPortWaitsForTheLessonsToEnd()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.Lesson.Step = 10;
        TaskForce alpha = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "alpha")), charlie = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "charlie"));
        Assert.True(Lessons.RefusedUnit(state, alpha) == null && Lessons.RefusedUnit(state, charlie) == null && alpha.PortId == "istanbul" && charlie.PortId == "istanbul",
                    "(lesson 10: both groups opened, both at Istanbul)");
        var model = new BaseScreenViewModel(sim, state.Base("istanbul"), new Pictures(), new Faces(), t => { }, t => { }, t => { }, (b, a) => { });
        model.Refresh();
        BaseShipRow row = model.TaskForces.First(g => g.TaskForce == charlie).Ships.Last();
        Hull ship = row.Ship;
        row.Selected = true;
        model.MoveTarget = model.MoveTargets.IndexOf(alpha.Name);
        model.MoveCommand.Execute(null);
        Starts(model.Message, "Orders at Istanbul open when the lessons end. Now: ", "lesson 10: Move");
        Assert.True(charlie.Ships.Contains(ship) && !alpha.Ships.Contains(ship), "lesson 10: she stays in Landing Group Charlie");
        Lessons.Finish(state, sim.Fronts);
        model.Refresh();
        row = model.TaskForces.First(g => g.TaskForce == charlie).Ships.First(s => s.Ship == ship);
        row.Selected = true;
        model.MoveTarget = model.MoveTargets.IndexOf(alpha.Name);
        model.MoveCommand.Execute(null);
        Assert.True(alpha.Ships.Contains(ship) && model.Message == $"1 ship moved to {alpha.Name}.", $"after Free play: moved ({model.Message})");
    }

    // ((Tutorial fixes: locked by default, and offering terms ends the war) Offer terms, on the top bar and the Victory window's
    // war-will page, is an order no lesson opens ("war.terms"). With the talks open and our side far enough ahead to offer them: the war-will
    // page's button is grey with "Opens when the lessons end." as its tip in every lesson, and a click that gets by offers nothing; the top bar's
    // button asks the same key and raises the lessons' line; after Free play the button is lit and puts our terms' paper up.
    public static void OfferingTermsWaitsForTheLessonsToEnd()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        string enemy = WarEnding.EnemyOf(state, state.PlayerSideId);
        state.WarWill.Will[enemy] = 8;
        Assert.True(WarEnding.TermsAvailable(state), "(their war will at 8, ours at 60: our terms can be offered)");
        var victory = new VictoryPanelViewModel(sim, new Pictures(), p => { });
        int count = state.Definition.lessons.steps.Count;
        for (int step = 1; step <= count + 1; step++)
        {
            state.Lesson.Step = step;
            victory.Refresh();
            Starts(LessonGates.Refused(state, LessonGates.Terms), "Offering terms opens when the lessons end. Now: ", $"step {step}: the key");
            Assert.True(!victory.WarWill.CanOfferTerms && victory.WarWill.OfferTermsTip == "Opens when the lessons end.", $"step {step}: the page's button grey ({victory.WarWill.OfferTermsTip})");
            victory.WarWill.OfferTermsCommand.Execute(null);
            Assert.True(state.WarWill.Offer == null && !state.Decided, $"step {step}: nothing offered");
        }
        string bar = Source("UI", "TopBar", "TopBarViewModel.cs");
        int gate = bar.IndexOf("if (Lessons.Refused(_sim.State, Tutorial.LessonGates.Terms) is string locked)", StringComparison.Ordinal), ask = bar.IndexOf("WarEnding.AskTerms(_sim.State)", StringComparison.Ordinal);
        Assert.True(gate > 0 && ask > gate && bar.Substring(gate, ask - gate).Contains("GameAlerts.Raise(locked);") && bar.Substring(gate, ask - gate).Contains("return;"),
                    "the top bar's OFFER TERMS asks the lock first and raises its line");
        Lessons.Finish(state, sim.Fronts);
        victory.Refresh();
        Assert.True(victory.WarWill.CanOfferTerms && victory.WarWill.OfferTermsTip.StartsWith("Offer the enemy our terms"), $"after Free play: lit ({victory.WarWill.OfferTermsTip})");
        victory.WarWill.OfferTermsCommand.Execute(null);
        Assert.True(state.WarWill.Offer?.Kind == PeaceKind.OurTerms, "after Free play: our terms' paper is up");
    }

    // ((Tutorial fixes: planning, handing down, more time, call off (admiralty.plan) opened by no lesson) The Admiralty
    // window's More time, Call off and Take back ask the lock as planning and handing down do. No operation exists while the lessons run (their
    // own orders are single orders, and planning one is refused), so there is nothing to press them on: their sources are read for the gate.
    public static void TheAdmiraltysMoreTimeCallOffAndTakeBackAskTheLock()
    {
        string planner = Source("UI", "Strategy", "AdmiraltyPlanner.cs"), handed = Source("UI", "Strategy", "AdmiraltyHanded.cs");
        const string gate = "if (LessonRefuses(Tutorial.LessonGates.AdmiraltyPlan))";
        foreach ((string source, string method, string call) in new[] { (planner, "private void AskMoreTime()", "_sim.Admiralty.MoreTime(operation)"),
                     (planner, "private void AskCallOff()", "_sim.Admiralty.CallOff(operation)"), (handed, "private void AskTakeBack()", "_sim.Admiralty.TakeBack(operation)") })
        {
            int from = source.IndexOf(method, StringComparison.Ordinal), to = source.IndexOf(call, StringComparison.Ordinal);
            Assert.True(from > 0 && to > from && source.Substring(from, to - from).Contains(gate), $"{method}: asks the lock before {call}");
        }
        CampaignSim sim = NewSim();
        for (int step = 1; step <= sim.State.Definition.lessons.steps.Count + 1; step++)
        {
            sim.State.Lesson.Step = step;
            Starts(LessonGates.Refused(sim.State, LessonGates.AdmiraltyPlan), "Planning or changing an operation opens when the lessons end.", $"step {step}: the key");
        }
    }

    // ((The never-locked list) The contact flow (scene, Deploy, odds, viewer), saving and loading, the pause menu, the battle report and
    // the papers that hold the clock, the opening SITREP, the clock's driver (Space, F7) and the error window never ask the lock: no lesson key, no
    // lesson clause in their sources. (Nor the Guide, the Encyclopedia or Messages; the Options only for the EMCON default.) Selecting: the map's left click leaves RightClickOrdersPatch before any refusal.
    public static void TheNeverLockedScreensNeverAskTheLock()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        var files = new List<string>();
        foreach (string folder in new[] { "Contact", "Saves", "Report", "Viewer" })
            files.AddRange(Directory.GetFiles(Path.Combine(repo, "src", "UI", folder), "*.cs"));
        files.Add(Path.Combine(repo, "src", "Game", "Patches", "PauseMenuPatch.cs"));
        files.Add(Path.Combine(repo, "src", "Game", "Session", "CampaignDriver.cs"));
        files.Add(Path.Combine(repo, "src", "Game", "Patches", "TimeStepPatch.cs"));
        // ((Options, Guide, Encyclopedia and Messages open) The Guide, its Encyclopedia and Messages ask nothing either (they
        // show things, the SITREP's paper never locked); the Options only the EMCON default's order key, an order to his groups.)
        files.AddRange(Directory.GetFiles(Path.Combine(repo, "src", "UI", "Strategy"), "Guide*.cs"));
        files.Add(Path.Combine(repo, "src", "UI", "Strategy", "MessagesViewModel.cs"));
        files.Add(Path.Combine(repo, "src", "UI", "Report", "SitrepViewModel.cs"));
        string options = File.ReadAllText(Path.Combine(repo, "src", "UI", "Strategy", "OptionsViewModel.cs"));
        Assert.True(Count(options, "Lessons.Refused") == 1 && options.Contains("LessonGates.Order(\"emcon:\" + mode)") && !options.Contains("LessonRefuses"),
                    "the Options ask the lock for the EMCON default alone");
        string[] asks = { "LessonGates", "Lessons.Refused", "Lessons.Allows", "LessonRefuses", "OutsideText", "OutsideBaseText", "MayOrder", "RefusedUnit", "RefusedBase" };
        foreach (string file in files)
        {
            string text = File.ReadAllText(file);
            foreach (string ask in asks)
                Assert.True(!text.Contains(ask), $"{Path.GetFileName(file)} asks the lock ({ask})");
        }
        string patch = File.ReadAllText(Path.Combine(repo, "src", "Game", "Patches", "RightClickOrdersPatch.cs"));
        int left = patch.IndexOf("mouse.RightButton != MouseButtonState.Pressed", StringComparison.Ordinal), firstRefusal = patch.IndexOf("OutsideText", StringComparison.Ordinal);
        Assert.True(left > 0 && firstRefusal > left, "a left click (selecting) returns to the game before any refusal");
    }

    // ((Tutorial) WEATHER and the map tools flyout open in every lesson from the first and on the last page;
    // the Fleet panel and the Economy stay shut; the Formation Manager ("bar.forces") stays shut until Free play, opened by no lesson: the
    // campaign screen keeps it down while the lock holds it, whatever the saved options say (UpdateForces), and puts it back as they say when Free
    // play ends the lessons (LessonsEnded). The window itself runs only in the game: read from the source.
    public static void TheFormationManagerWaitsForFreePlay()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        int count = state.Definition.lessons.steps.Count;
        Assert.True(state.Definition.lessons.steps[0].opens.Contains(LessonGates.Weather) && state.Definition.lessons.steps[0].opens.Contains(LessonGates.Tools),
                    "lesson 1 opens WEATHER and the map tools");
        Assert.True(state.Definition.lessons.steps.All(s => !s.opens.Contains(LessonGates.Forces)), "no lesson opens the Formation Manager");
        for (int step = 1; step <= count + 1; step++)
        {
            state.Lesson.Step = step;
            string at = step > count ? "the last page" : $"lesson {step}";
            Assert.True(LessonGates.Refused(state, LessonGates.Weather) == null && LessonGates.Refused(state, LessonGates.Tools) == null, $"{at}: WEATHER and the map tools open");
            Assert.True(!Lessons.Allows(state, LessonGates.Forces) && LessonGates.Refused(state, LessonGates.Forces) != null
                        && !Lessons.Allows(state, LessonGates.Panel("fleet")) && !Lessons.Allows(state, LessonGates.Panel("economy")),
                        $"{at}: the Formation Manager, the Fleet panel and the Economy shut");
        }
        Lessons.Finish(state, sim.Fronts);
        Assert.True(Lessons.Allows(state, LessonGates.Forces) && Lessons.Allows(state, LessonGates.Weather) && Lessons.Allows(state, LessonGates.Tools), "after Free play: all open");
        string ui = Source("UI", "CampaignUI.cs"), lessons = Source("UI", "CampaignUI.Lessons.cs");
        int update = ui.IndexOf("private void UpdateForces()", StringComparison.Ordinal), shown = ui.IndexOf("WindowService.Show(ForcesWindow", update, StringComparison.Ordinal);
        Assert.True(update > 0 && shown > update && ui.Substring(update, shown - update).Contains("bool show = ForcesWanted && Lessons.Allows(_sim.State, LessonGates.Forces) && "),
                    "the window kept down while the lock holds it, whatever the options say");
        int ended = lessons.IndexOf("private void LessonsEnded()", StringComparison.Ordinal);
        Assert.True(ended > 0 && lessons.IndexOf("UpdateForces();", ended, StringComparison.Ordinal) is int back && back > ended
                    && back < lessons.IndexOf("private bool LessonRefuses(", ended, StringComparison.Ordinal), "Free play puts it back as the options say");
        Assert.True(Source("UI", "Strategy", "GuideViewModel.cs").Contains("B(\"Open from lesson 1: WEATHER, and the map tools with LAYERS, INTEL and DRAW.\")"), "the Guide says so");
    }

    // --- Nothing is hidden ---------------------------------------------------------------------------------

    private static string Source(params string[] path)
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        return File.ReadAllText(Path.Combine(new[] { repo, "src" }.Concat(path).ToArray())).Replace("\r\n", "\n");
    }

    private static int Count(string text, string part)
    {
        int n = 0;
        for (int at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
            n++;
        return n;
    }

    // (View 3: "A click on something the lesson has not opened is refused with one line") The line taken for the LESSON strip under the top bar
    // (LessonLine) in place of the game's alert, shown for its seconds; a unit's refused line too (Career.OutsideText's lesson clause); any other
    // line, or once the lessons end, left to the game's alert. The strip drawn as the PAUSED line is, its tag "LESSON" in the lesson card's
    // orange with dark text; every alert offered to it first (GameAlerts.Intercept, set by the campaign screen).
    public static void ARefusedClickShowsOnTheLessonLine()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        var line = new LessonLine();
        string refused = LessonGates.Refused(state, LessonGates.Panel("shipyard"));
        Assert.True(line.Take(state, refused, 100) && line.At(state, 100) == refused && line.At(state, 100 + LessonLine.Seconds - 0.1) == refused, $"taken and shown: {refused}");
        Assert.True(line.At(state, 100 + LessonLine.Seconds + 0.1) == null, "gone after its seconds");
        Assert.True(!line.Take(state, "Outside your command: Surface Group Bravo is under CTF 60. You can look, not give orders.", 200)
                    && !line.Take(state, "The situation report can be read again once the contact is settled.", 200) && line.At(state, 200) == null, "other lines left to the game's alert");
        TaskForce charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie");
        string unit = Career.OutsideText(state, charlie);
        Assert.True(line.Take(state, unit, 300) && line.At(state, 300) == unit, $"a unit's refused line too: {unit}");
        Lessons.Finish(state, sim.Fronts);
        Assert.True(line.At(state, 301) == null && !line.Take(state, refused, 302), "the lessons over: nothing taken");
        string bar = Source("UI", "TopBar", "TopBar.xaml");
        int strip = bar.IndexOf("Visibility=\"{Binding LessonVisibility}\"", StringComparison.Ordinal), tag = bar.IndexOf("Text=\"LESSON\"", StringComparison.Ordinal);
        Assert.True(strip > bar.IndexOf("{Binding PausedVisibility}", StringComparison.Ordinal) && tag > strip
                    && bar.Substring(strip, tag - strip).Contains("<Border Background=\"#FFF0A030\" Padding=\"8,2\"") && bar.Substring(tag, 90).Contains("Foreground=\"#FF1B1D21\"")
                    && bar.Substring(strip, 200).Contains("Height=\"26\" Background=\"{DynamicResource Brush.Window.BackgroundDark}\"") && bar.Contains("Text=\"{Binding LessonText}\""),
                    "the strip under the PAUSED line, as it is drawn, its orange tag with dark text");
        Assert.True(Source("Game", "Session", "GameAlerts.cs").Contains("if (Intercept?.Invoke(text) == true)")
                    && Source("UI", "CampaignUI.Lessons.cs").Contains("GameAlerts.Intercept = text => _topBar.TakeLesson(text, UnityEngine.Time.unscaledTime);"),
                    "every alert offered to the strip first");
    }

    // (View 3: "Never locked: ... looking at any unit or base") No key for a base's window: none asked, none in the data, the opener asks nothing;
    // the real window of Sinop, which no lesson of 1-6 names, made in lesson 1, Surface Group Bravo's Sortie refused there with its line.
    public static void ABaseWindowOpensInLessonOneWithSortieRefused()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        Assert.True(!LessonGates.Keys(state).Any(k => k.StartsWith("base:", StringComparison.Ordinal)), "no key for a base's window");
        Assert.True(Definition.lessons.steps.All(s => s.opens.All(o => !o.StartsWith("base:", StringComparison.Ordinal))), "none in the lesson data");
        string ui = Source("UI", "CampaignUI.cs");
        int open = ui.IndexOf("private void OpenBase(BaseDefinition b)", StringComparison.Ordinal), made = ui.IndexOf("_baseScreen = new BaseScreenViewModel", open, StringComparison.Ordinal);
        Assert.True(open > 0 && made > open && !ui.Substring(open, made - open).Contains("LessonRefuses"), "the opener asks the lessons nothing");
        var model = new BaseScreenViewModel(sim, state.Base("sinop"), new Pictures(), new Faces(), t => { }, t => { }, t => { }, (b, a) => { });
        model.Refresh();
        TaskForce bravo = state.TaskForces.First(t => t.Name == "Surface Group Bravo");
        model.TaskForces.First(g => g.TaskForce == bravo).SortieCommand.Execute(null);
        Starts(model.Message, "Sortie for Surface Group Bravo opens in lesson 11, Supply. Now: ", "lesson 1: Bravo's Sortie at Sinop");
        Assert.True(!bravo.AtSea && !bravo.SailWhenCalm, "lesson 1: Bravo in port");
    }

    // (View 3: "Nothing is hidden") A group of his the lessons have not opened: DETAILS keep its status (the line only on a click), its name shown
    // as his, its MISSION shown; its orders listed, every one grey with the lesson that opens it (a flight by its squadron's). Opened, nothing
    // greyed by it; with no lessons, Career's own ways. The DETAILS panel and the menus ask exactly these (read in their sources: the game's
    // controls keep them out of these tests).
    public static void ALockedGroupKeepsItsStatusAndListsItsOrdersGrey()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce alpha = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "alpha")), charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie");
        Assert.True(LessonGates.Locked(state, alpha) && LessonGates.Locked(state, charlie), "lesson 1: both locked");
        Assert.True(Career.OutsideText(state, alpha) != null && LessonGates.HeaderRefusal(state, alpha) == null, "its DETAILS keep its status");
        Assert.True(LessonGates.ShowsAsHis(state, alpha) && !Career.MayOrder(state, alpha), "its name shown as his, an order still refused");
        List<OrderEntry> list = Orders();
        LessonGates.GreyAll(state, alpha, list);
        Assert.True(All(list).All(e => !e.Enabled && e.Tip == "Opens in lesson 4, Orders at sea."), $"every entry grey with Alpha's lesson ({string.Join(" / ", All(list).Select(e => e.Tip))})");
        list = Orders();
        LessonGates.GreyAll(state, charlie, list);
        Assert.True(All(list).All(e => !e.Enabled && e.Tip == "Opens in lesson 10, The landing."), "Charlie's: lesson 10's");
        int orions = Lessons.IdOf(state, "vp11");
        var flight = new Flight { Id = state.NextId(), Name = "Pelican 1", SideId = "blue", SquadronId = orions, UnitIni = "usn_p-3c", Position = state.Position(state.Base("sinop_field")) };
        state.Flights.Add(flight);
        Assert.True(LessonGates.Locked(state, flight) && Lessons.OpensInMover(state, flight) == "Opens in lesson 5, Search.", "a flight by its squadron's lesson");
        state.Lesson.Step = 4;
        list = Orders();
        LessonGates.GreyAll(state, alpha, list);
        Assert.True(!LessonGates.Locked(state, alpha) && LessonGates.Locked(state, charlie) && list[0].Enabled && list[0].Tip == "Sail there.", "lesson 4: Alpha open, nothing greyed by it");
        Lessons.Finish(state, sim.Fronts);
        Assert.True(!LessonGates.Locked(state, charlie) && LessonGates.HeaderRefusal(state, charlie) == Career.OutsideText(state, charlie)
                    && LessonGates.ShowsAsHis(state, charlie) == Career.MayOrder(state, charlie), "no lessons: Career's own ways");
        string details = Source("UI", "Details", "TaskForceDetailsViewModel.cs"), menu = Source("UI", "Map", "OrdersMenu.cs");
        Assert.True(details.Contains("HeaderLine = Tutorial.LessonGates.HeaderRefusal(state, TaskForce) ??") && details.Contains("Tutorial.LessonGates.ShowsAsHis(_sim.State, TaskForce)")
                    && details.Contains("Tutorial.LessonGates.Locked(_sim.State, TaskForce) && Map.OrdersMenu.TakesMissions(_sim, TaskForce)")
                    && Count(details, "Lessons.RefusedUnit(_sim.State, TaskForce) is string locked") == 2, "DETAILS: its status, its name, MISSION shown and refused on a click, a new name refused");
        Assert.True(menu.Contains("if (Tutorial.LessonGates.Locked(sim.State, mover))") && menu.Contains("Tutorial.LessonGates.GreyAll(sim.State, mover, entries);"), "its orders listed grey");
    }

    // ((View 3) A locked unit selected and right-clicked on its own symbol: its own grey menu, not the refusal line; on anything
    // else (the open sea, another group) the line as before; opened, or with no lessons, the old path. The patch asks this before the line.
    public static void ASelectedLockedUnitRightClickedOnItselfGetsItsGreyMenu()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce alpha = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "alpha")), charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie");
        Assert.True(LessonGates.OwnGreyMenu(state, alpha, alpha), "lesson 1: Alpha on itself, its grey menu");
        Assert.True(!LessonGates.OwnGreyMenu(state, alpha, null) && !LessonGates.OwnGreyMenu(state, alpha, charlie), "on the sea or another group: the line");
        state.Lesson.Step = 4;
        Assert.True(!LessonGates.OwnGreyMenu(state, alpha, alpha) && LessonGates.OwnGreyMenu(state, charlie, charlie), "lesson 4: Alpha open, the old path");
        Lessons.Finish(state, sim.Fronts);
        Assert.True(!LessonGates.OwnGreyMenu(state, charlie, charlie), "no lessons: the old path");
        string patch = Source("Game", "Patches", "RightClickOrdersPatch.cs");
        int grey = patch.IndexOf("UI.Tutorial.LessonGates.OwnGreyMenu(CampaignSession.Sim.State, mover, CampaignSession.Mirror.MoverOf(v) ?? v as TaskForce)", StringComparison.Ordinal);
        int line = patch.IndexOf("Core.Sim.Career.OutsideText(CampaignSession.Sim.State, mover) is string outside", StringComparison.Ordinal);
        Assert.True(grey > 0 && line > grey && patch.IndexOf("OrdersMenu.OpenOwnOnRelease(CampaignSession.Sim, mover);", grey, StringComparison.Ordinal) is int open && open > grey && open < line,
                    "the patch opens the own menu before the refusal line");
    }

    // The own menu's "Open MISSION panel", made after the orders' grey pass, follows the MISSION button ("bar.mission", lesson 5),
    // and a locked unit's own lesson.
    public static void TheOwnMenusMissionPanelEntryFollowsTheMissionButton()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce alpha = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "alpha")), charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie");
        List<OrderEntry> Panel() => new List<OrderEntry> { new OrderEntry { By = alpha, Key = LessonGates.MissionPanelEntry, Header = "Open MISSION panel", Order = () => null } };
        state.Lesson.Step = 4;
        List<OrderEntry> panel = Panel();
        LessonGates.GreyMenu(state, alpha, panel);
        Assert.True(!panel[0].Enabled && panel[0].Tip == "Opens in lesson 5, Search.", $"lesson 4: grey ({panel[0].Tip})");
        state.Lesson.Step = 5;
        panel = Panel();
        LessonGates.GreyMenu(state, alpha, panel);
        Assert.True(panel[0].Enabled, "lesson 5: lit with the MISSION button");
        panel = Panel();
        LessonGates.GreyMenu(state, charlie, panel);
        Assert.True(!panel[0].Enabled && panel[0].Tip == "Opens in lesson 10, The landing.", "a locked unit's: its own lesson");
        string menu = Source("UI", "Map", "OrdersMenu.cs");
        int own = menu.IndexOf("private static List<OrderEntry> OwnEntries(", StringComparison.Ordinal);
        Assert.True(own > 0 && menu.IndexOf("Tutorial.LessonGates.GreyMenu(sim.State, mover, panel);", own, StringComparison.Ordinal) > own, "the own menu greys it");
    }

    // ((The right-click menu's "Details…") The rule: looking at a unit is never locked. The own menu's
    // Details… (a Look, no Order) stays lit in every pass the lessons make over a menu, for an open unit and for a locked one, with the
    // entries beside it greyed as before ("Air ops", an order, among them); and it is no group of choices.
    public static void TheOwnMenusDetailsEntryIsNeverGreyed()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        TaskForce alpha = state.TaskForces.First(t => t.Id == Lessons.IdOf(state, "alpha")), charlie = state.TaskForces.First(t => t.Name == "Landing Group Charlie");
        int looked = 0;
        List<OrderEntry> Foot(Mover by) => new List<OrderEntry>
        {
            new OrderEntry { By = by, Key = "airops", Header = "Air ops", Order = () => null },
            new OrderEntry { Kind = OrderEntryKind.Separator },
            new OrderEntry { By = by, Key = LessonGates.MissionPanelEntry, Header = "Open MISSION panel", Order = () => null },
            new OrderEntry { By = by, Key = "details", Header = "Details…", Look = () => looked++ },
        };
        foreach (int step in new[] { 1, 4, 5, 10 })
        {
            state.Lesson.Step = step;
            foreach (TaskForce unit in new[] { alpha, charlie })
            {
                List<OrderEntry> foot = Foot(unit);
                LessonGates.GreyMenu(state, unit, foot);
                LessonGates.Grey(state, foot);
                LessonGates.GreyAll(state, unit, foot);
                OrderEntry airOps = foot[0], details = foot[3];
                Assert.True(details.Enabled && details.Tip == null, $"lesson {step}, {unit.Name}: Details… lit, no tip ({details.Tip})");
                Assert.True(details.Order == null && details.Look != null, $"lesson {step}: Details… is a look, no order (nothing for OrdersMenu.Give to refuse)");
                Assert.True(!airOps.Enabled && airOps.Tip != null, $"lesson {step}, {unit.Name}: Air ops grey as before ({airOps.Tip})");
            }
        }
        OrderEntry look = Foot(alpha)[3];
        Assert.True(!look.IsGroup && look.Order == null, "a Look: neither an order nor a group of choices");
        look.Look();
        Assert.True(looked == 1, "its click looks");
        Lessons.Finish(state, sim.Fronts);
        List<OrderEntry> free = Foot(alpha);
        LessonGates.GreyMenu(state, alpha, free);
        Assert.True(free.Where(e => e.Kind == OrderEntryKind.Item).All(e => e.Enabled), "no lessons: nothing greyed");
        string gates = Source("UI", "Lessons", "LessonGates.cs");
        Assert.True(Count(gates, "|| entry.Look != null)") == 2, "both passes leave a Look alone (GreyOne, GreyAll)");
    }

    // The MISSION panel's ticks honour their greying (the box disabled, IsOn doing nothing then); CarrierAir.Prepare asks the
    // lessons first, so no campaign pays for finding a carrier's group.
    public static void TheMissionTicksAndCarrierAirHonourTheLessons()
    {
        string xaml = Source("UI", "Mission", "MissionPanel.xaml"), row = Source("UI", "Mission", "MissionPanelViewModel.cs"), air = Source("Core", "Sim", "CarrierAir.cs");
        Assert.True(xaml.Contains("IsChecked=\"{Binding IsOn, Mode=TwoWay}\" IsEnabled=\"{Binding Enabled}\""), "the tick's box disabled with its row");
        int isOn = row.IndexOf("public bool IsOn", StringComparison.Ordinal);
        Assert.True(isOn > 0 && row.IndexOf("if (!_enabled)", isOn, StringComparison.Ordinal) is int guard && guard > isOn && guard < row.IndexOf("Entry?.Turn?.Invoke(value)", isOn, StringComparison.Ordinal),
                    "a greyed tick turns nothing");
        Assert.True(air.Contains("if (Lessons.Running(_state) && GroupOf(hull) is TaskForce held && Lessons.Grounds(_state, held.SideId))"), "the lessons asked first");
    }

    // --- Lessons 7 to 10 ------------------------------------------------------------------------------------------------------------

    // An Admiralty window's pictures that keep the alerts it raises (the lesson's lines among them).
    private sealed class Alerting : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public readonly List<string> Alerts = new List<string>();
        public ImageSource Portrait(string file) => _image;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => _image;
        public ImageSource Flag(string nation) => _image;
        public ImageSource Profile(string unitIni) => _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) => Alerts.Add(message);
    }

    // ((Lesson 9: the Strike loadout the only loadout listed for them) The real AIR OPS at Sinop with the F/A-18A: before lesson 9
    // LAUNCH refused with its line; from lesson 9 only Strike is listed and LAUNCH arms and sends them; READY, ALERT and REBASE refused with their
    // own lines (no lesson opens them for VMFA-314), FRONT SUPPORT's key shut until lesson 12; the P-3C still lists AntiShip alone; VP-11's ALERT, which
    // lesson 5 never asked for, shut.
    public static void AirOpsInLessonNineListsStrikeAloneForTheHornets()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseDefinition field = state.Base("sinop_field");
        Squadron hornets = state.Squadron(Lessons.IdOf(state, "vmfa314")), orions = state.Squadron(Lessons.IdOf(state, "vp11"));
        state.Lesson.Step = 8;
        var model = new AirOpsViewModel(sim, new Pictures(), field, "usn_fa-18a", m => { });
        model.Refresh();
        Assert.True(model.Loadouts.Count > 1, $"lesson 8: no loadout of the F/A-18A named yet, all listed ({model.Loadouts.Count})");
        model.LaunchCommand.Execute(null);
        Starts(model.Message, "Launching from VMFA-314 opens in lesson 9, Air strike. Now: ", "lesson 8: LAUNCH");
        state.Lesson.Step = 9;
        model.Refresh();
        Assert.True(model.Loadouts.Count == 1 && model.Loadouts[0].Name == "Strike", $"lesson 9: only Strike listed ({string.Join(", ", model.Loadouts.Select(l => l.Name))})");
        int pending = state.PendingFlights.Count;
        model.ReadyCommand.Execute(null);
        Starts(model.Message, "READY for VMFA-314 opens when the lessons end. Now: launch four F/A-18As", "lesson 9: READY");
        model.AlertCommand.Execute(null);
        Starts(model.Message, "ALERT for VMFA-314 opens when the lessons end.", "lesson 9: ALERT");
        model.RebaseCommand.Execute(null);
        Starts(model.Message, "REBASE for VMFA-314 opens when the lessons end.", "lesson 9: REBASE");
        Starts(LessonGates.Refused(state, LessonGates.FrontSupport(hornets.Id)), "FRONT SUPPORT for VMFA-314 opens in lesson 12, The land war.", "lesson 9: FRONT SUPPORT");
        Assert.True(state.PendingFlights.Count == pending, "none of them armed anything");
        model.LaunchCommand.Execute(null);
        Assert.True(state.PendingFlights.Any(p => p.SquadronId == hornets.Id && p.LaunchWhenReady && p.LoadoutName == "Strike") || state.Flights.Any(f => f.SquadronId == hornets.Id),
                    $"lesson 9: LAUNCH sends them with Strike ({model.Message})");
        var orion = new AirOpsViewModel(sim, new Pictures(), field, orions.Airframes.First().UnitIni, m => { });
        orion.Refresh();
        Assert.True(orion.Loadouts.Count == 1 && orion.Loadouts[0].Name == "AntiShip", $"the P-3C: AntiShip alone ({string.Join(", ", orion.Loadouts.Select(l => l.Name))})");
        orion.AlertCommand.Execute(null);
        Starts(orion.Message, "ALERT for VP-11 Detachment opens when the lessons end.", "VP-11's ALERT, never asked for");
    }

    // ((Lesson 7: "It opens the Admiralty window (to read the order)") The real Admiralty window in lesson 7: the Orders tab only, the Command and
    // Commanders tabs refused with their line; planning refused; after Free play both open.
    public static void TheAdmiraltyWindowOpensToReadTheOrderOnly()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.Lesson.Step = 7;
        var pictures = new Alerting();
        var model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
        model.Refresh();
        Assert.True(LessonGates.Refused(state, LessonGates.Panel("admiralty")) == null, "lesson 7: the window opens");
        model.Tabs.Choose(model.CommandTab);
        model.Tabs.Choose(model.CommandersTab);
        Assert.True(model.OrdersTab.Chosen && !model.CommandTab.Chosen && !model.CommandersTab.Chosen, "the Command and Commanders tabs refused");
        Assert.True(pictures.Alerts.Count == 2 && pictures.Alerts.All(a => a.StartsWith("The Admiralty's Command and Commanders tabs open when the lessons end. Now: ")),
                    string.Join(" | ", pictures.Alerts));
        model.PlanSwitch.Command.Execute(null);
        Assert.True(pictures.Alerts.Count == 3 && pictures.Alerts[2].StartsWith("Planning or changing an operation opens when the lessons end."), $"planning refused: {pictures.Alerts.LastOrDefault()}");
        Lessons.Finish(state, sim.Fronts);
        model.Tabs.Choose(model.CommandTab);
        Assert.True(model.CommandTab.Chosen && pictures.Alerts.Count == 3, "after Free play: the Command tab");
    }

    // ((Lesson 8) The real Intelligence window notes what the lesson ticks: SATELLITES chosen, a base picked on ORDER OF BATTLE by the player (not
    // the list's own first choice); the campaign screen notes the window open and hands these to Lessons.Note.
    public static void TheIntelligenceWindowNotesLessonEight()
    {
        CampaignSim sim = NewSim();
        var noted = new List<string>();
        var vm = new DynamicCampaignMod.UI.Intel.IntelWindowViewModel(sim, _ => { }) { Noted = noted.Add };
        vm.ChooseTab(1);
        vm.ChooseTab(2);
        Assert.True(noted.SequenceEqual(new[] { Lessons.IntelSatellites }), $"SATELLITES noted: {string.Join(", ", noted)}");
        vm.ChooseTab(3);
        vm.Refresh();
        Assert.True(noted.Count == 1, "the list's own first base: not noted");
        var row = vm.EnemyBases.First(b => b.Key == "novorossiysk");
        row.SelectCommand.Execute(null);
        Assert.True(noted.Last() == Lessons.IntelBase + "novorossiysk", $"Novorossiysk picked: {noted.Last()}");
        string ui = Source("UI", "CampaignUI.Lessons.cs");
        Assert.True(ui.Contains("_strategy.Intel.Noted = what => Lessons.Note(_sim.State, what);") && ui.Contains("if (WindowService.IsOpen(IntelWindow))\n                Lessons.Note(state, Lessons.IntelOpened);"),
                    "the screen notes the window open and hands the window's notes on");
    }

    // ((Lessons 9 and 10) The orders lists: lesson 9 lights Strike a base on Varna alone (not another base, not the rail); lesson 10 lights Invade
    // Varna and Cover a landing on Charlie, not Invade Odessa, a beach, a flight's Fly here or RTB, which no lesson opens; the panels' RTB and
    // Land at ask their keys; the map's right-click course gives a flight its own key.
    public static void LessonsNineAndTenLightTheirOrdersAlone()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        int charlie = Lessons.IdOf(state, "charlie");
        Func<string> given = () => null;
        List<OrderEntry> Entries()
        {
            var strike = new OrderEntry { Key = "strike", Header = "Strike a base" };
            strike.Children.Add(new OrderEntry { Key = "strike:varna", Header = "Varna", Order = given });
            strike.Children.Add(new OrderEntry { Key = "strike:odessa", Header = "Odessa", Order = given });
            var cover = new OrderEntry { Key = "coverlanding", Header = "Cover a landing" };
            cover.Children.Add(new OrderEntry { Key = $"coverlanding:{charlie}", Header = "Landing Group Charlie", Order = given });
            return new List<OrderEntry>
            {
                strike, new OrderEntry { Key = "strikerail", Header = "Strike a rail target", Order = given }, new OrderEntry { Key = "invade:varna", Header = "Invade Varna", Order = given },
                new OrderEntry { Key = "invade:odessa", Header = "Invade Odessa", Order = given }, cover, new OrderEntry { Key = "landbeach", Header = "Land on this beach", Order = given },
                new OrderEntry { Key = "fly", Header = "Fly here", Order = given }, new OrderEntry { Key = "rtb", Header = "Return to base", Order = given },
            };
        }
        state.Lesson.Step = 9;
        List<OrderEntry> list = Entries();
        LessonGates.Grey(state, list);
        Assert.True(list[0].Enabled && list[0].Children[0].Enabled && !list[0].Children[1].Enabled && list[0].Children[1].Tip == "Opens when the lessons end.", "lesson 9: Strike a base on Varna alone");
        Assert.True(!list[1].Enabled && !list[2].Enabled && list[2].Tip == "Opens in lesson 10, The landing." && !list[4].Enabled && !list[6].Enabled && !list[7].Enabled, "lesson 9: the rest grey");
        state.Lesson.Step = 10;
        list = Entries();
        LessonGates.Grey(state, list);
        Assert.True(list[2].Enabled && !list[3].Enabled && list[4].Enabled && list[4].Children[0].Enabled && !list[5].Enabled && !list[6].Enabled && list[6].Tip == "Opens when the lessons end." && !list[7].Enabled,
                    "lesson 10: Invade Varna and Cover a landing on Charlie lit; Invade Odessa, a beach, Fly here, RTB grey");
        Starts(LessonGates.OrderRefused(state, list[6]), "Fly here opens when the lessons end. Now: land Landing Group Charlie at Varna", "Fly here clicked");
        var flight = new Flight { Id = state.NextId(), Name = "Hornet 1", SideId = "blue", SquadronId = Lessons.IdOf(state, "vmfa314"), UnitIni = "usn_fa-18a" };
        Assert.True(LessonGates.CourseOf(flight) == LessonGates.Fly && LessonGates.CourseOf(state.TaskForces.First(t => t.Id == charlie)) == LessonGates.Course, "a flight's right-click course: its own key");
        string bar = Source("UI", "BottomBar", "BottomBarViewModel.cs"), details = Source("UI", "Details", "FlightDetailsViewModel.cs"), patch = Source("Game", "Patches", "RightClickOrdersPatch.cs");
        Assert.True(bar.Contains("Lessons.Refused(_sim.State, Tutorial.LessonGates.Rtb, \"RTB\")") && details.Contains("Lessons.Refused(_sim.State, Tutorial.LessonGates.Rtb, \"RTB\")")
                    && details.Contains("Lessons.Refused(_sim.State, Tutorial.LessonGates.LandAt, \"Land at\")") && patch.Contains("UI.Tutorial.LessonGates.CourseOf(mover)"),
                    "RTB, Land at and the map's course ask their keys");
    }

    // ((Lesson 11: "the escort level stays locked in the lesson, as do the sliders, Buy tonnage and Airlifts") The real Logistics window in
    // lesson 11: it opens; a lane's escort level and Buy tonnage refused with their line in its message, nothing bought; the airlifts ask their
    // key; after Free play the escort level is set.
    public static void LogisticsInLessonElevenIsThereToRead()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.Lesson.Step = 11;
        Assert.True(LessonGates.Refused(state, LessonGates.Panel("convoys")) == null, "lesson 11: Logistics opens");
        var model = new ConvoysViewModel(sim, new Pictures(), b => { }, b => { }, p => { });
        model.Refresh();
        Assert.True(model.SeaLanes.Count > 0, $"(its lanes: {model.SeaLanes.Count})");
        int points = state.PointsOf("blue");
        model.SeaLanes[0].Escorts[2].Command.Execute(null);
        Starts(model.Message, "A lane's escort level opens when the lessons end. Now: open Logistics", "lesson 11: Strong escorts");
        model.BuyCommand.Execute(null);
        Starts(model.Message, "Buying tonnage opens when the lessons end.", "lesson 11: Buy tonnage");
        Assert.True(state.PointsOf("blue") == points && model.SeaLanes[0].Escorts[0].On, "nothing bought, the lane's escort still None");
        Starts(LessonGates.Refused(state, LessonGates.Airlift), "An airlift opens when the lessons end.", "lesson 11: an airlift");
        string logistics = Source("UI", "Strategy", "ConvoysViewModel.cs");
        Assert.True(Count(logistics, "Lessons.Refused(_sim.State, Tutorial.LessonGates.Airlift)") == 2 && logistics.Contains("Lessons.Refused(_sim.State, Tutorial.LessonGates.Escort)")
                    && logistics.Contains("Lessons.Refused(_sim.State, Tutorial.LessonGates.Tonnage)"), "sending and buying an airlift, the escort level and Buy tonnage ask their keys");
        Lessons.Finish(state, sim.Fronts);
        // ((1.0.3, B13) Picked, then set by the lane's Set.)
        model.SeaLanes[0].Escorts[1].Command.Execute(null);
        model.SeaLanes[0].SetCommand.Execute(null);
        Assert.True(!model.Message.Contains("lessons") && model.SeaLanes[0].Escorts[1].On, $"after Free play: Light escorts set ({model.Message})");
    }

    // ((Lesson 12) The real AIR OPS at Sinop for VMFA-314: FRONT SUPPORT refused in lesson 11 with lesson 12's line; in lesson 12 (its Air support
    // order raised as it begins) the list offers Thrace and ASSIGN puts the squadron on it.
    public static void FrontSupportOpensInLessonTwelve()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        BaseDefinition field = state.Base("sinop_field");
        state.Lesson.Step = 11;
        var model = new AirOpsViewModel(sim, new Pictures(), field, "usn_fa-18a", m => { });
        model.Refresh();
        model.FrontCommand.Execute(null);
        Starts(model.Message, "FRONT SUPPORT for VMFA-314 opens in lesson 12, The land war. Now: ", "lesson 11: FRONT SUPPORT");
        state.Lesson.Step = 12;
        Lessons.Check(sim);
        Assert.True(state.Lesson.AirSupportOrder != 0, $"(the order raised: {state.Lesson.AirSupportRefused})");
        model.Refresh();
        Assert.True(model.Loadouts.Count == 1 && model.Loadouts[0].Name == "Strike", "Strike alone listed");
        model.FrontCommand.Execute(null);
        model.Refresh();
        Assert.True(model.FrontRows.Any(r => r.FrontId == "thrace" && r.Can && r.Selected), $"lesson 12: Thrace listed and chosen ({model.Message}; {string.Join(", ", model.FrontRows.Select(r => $"{r.Front} {r.Order}"))})");
        model.FrontGoCommand.Execute(null);
        Assert.True(state.FrontSupports.Any(s => s.FrontId == "thrace" && s.SquadronId == Lessons.IdOf(state, "vmfa314")), $"ASSIGN: VMFA-314 on Thrace ({model.FrontFoot})");
        Lessons.Check(sim);
        Assert.True(state.Lesson.Step == 13, "lesson 12 over");
    }

    // ((Lesson 13: "It opens the Shipyard window and ORDER (ships; aircraft and amphibious tabs may be looked at)") The real Shipyard: in lesson 12
    // ORDER refused; in lesson 13 the Aircraft and Amphibious tabs' ORDER refused with their line, the Ships tab's ORDER places the order.
    public static void TheShipyardOrdersFromItsShipsTabInLessonThirteen()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        state.Points["blue"] = 5000;
        var model = new ProcurementViewModel(sim, new Pictures());
        ShipyardRow Pick(int tab, Func<CatalogueEntry, bool> which)
        {
            model.Tabs.Items[tab].Command.Execute(null);
            model.Refresh();
            ShipyardRow row = model.Groups.SelectMany(g => g.Rows).First(r => which(r.Entry) && sim.Shipyards.Unlocked(r.Entry) && sim.Shipyards.JoinsAt(r.Entry, null) != null);
            row.SelectCommand.Execute(null);
            model.Refresh();
            return row;
        }
        var (cheapest, _) = sim.Shipyards.CheapestShip("blue");
        state.Lesson.Step = 12;
        Pick(0, e => e == cheapest);
        model.OrderCommand.Execute(null);
        Starts(model.Message, "Ordering ships opens in lesson 13, The yard. Now: ", "lesson 12: ORDER");
        state.Lesson.Step = 13;
        int orders = state.BuildOrders.Count;
        Pick(1, e => e.aircraft);
        model.OrderCommand.Execute(null);
        Starts(model.Message, "Ordering aircraft opens when the lessons end. Now: open the Shipyard", "lesson 13: the Aircraft tab's ORDER");
        Pick(2, e => !e.aircraft);
        model.OrderCommand.Execute(null);
        Starts(model.Message, "Ordering assault ships opens when the lessons end.", "lesson 13: the Amphibious tab's ORDER");
        Assert.True(state.BuildOrders.Count == orders, "nothing ordered from those tabs");
        Pick(0, e => e == cheapest);
        model.OrderCommand.Execute(null);
        Assert.True(state.BuildOrders.Count == orders + 1 && model.Message.StartsWith("Ordered: "), $"lesson 13: the Ships tab's ORDER ({model.Message})");
    }

    // ((Lessons 11 to 14) The campaign screen notes what they ask him to read: Logistics and the base on its Bases tab, Fronts, the Shipyard,
    // Victory and its war-will page; the real Victory window shows its war-will page first under the war-will rules.
    public static void TheScreenNotesLessonsElevenToFourteen()
    {
        string ui = Source("UI", "CampaignUI.Lessons.cs");
        foreach (string line in new[] { "Lessons.Note(state, Lessons.LogisticsOpened);", "Lessons.Note(state, Lessons.LogisticsBase + _strategy.Convoys.Base.BaseId);",
                     "Lessons.Note(state, Lessons.FrontsOpened);", "Lessons.Note(state, Lessons.ShipyardOpened);", "Lessons.Note(state, Lessons.VictoryOpened);", "Lessons.Note(state, Lessons.WarWillRead);" })
            Assert.True(ui.Contains(line), $"noted: {line}");
        Assert.True(ui.Contains("if (_strategy.Convoys.SupplyTab.Chosen && _strategy.Convoys.Base.BaseId != null)") && ui.Contains("if (_strategy.Victory.WarWillVisibility == Noesis.Visibility.Visible)"),
                    "the base only on the Bases tab, the war-will page only when shown");
        CampaignSim sim = NewSim();
        var victory = new VictoryPanelViewModel(sim, new Pictures(), p => { });
        victory.Refresh();
        Assert.True(victory.FirstTab.Chosen && victory.WarWillVisibility == Visibility.Visible, "Victory opens on its war-will page");
    }

    // (The list the grey pass is tried on: a course, Search with two sizes, Keep relieved (a tick), RTB.)
    private static List<OrderEntry> Orders()
    {
        Func<string> given = () => null;
        var search = new OrderEntry { Key = "search", Header = "Search an area" };
        search.Children.Add(new OrderEntry { Key = "search:40", Header = "80 nm across...", Order = given });
        search.Children.Add(new OrderEntry { Key = "search:draw", Header = "Draw area…", Order = given });
        return new List<OrderEntry>
        {
            new OrderEntry { Key = "course", Header = "Course", Order = given, Tip = "Sail there." },
            search,
            new OrderEntry { Kind = OrderEntryKind.Toggle, Key = "keep", Header = "Keep relieved", Turn = on => { } },
            new OrderEntry { Key = "rtb", Header = "Return to base", Order = given },
        };
    }

    private static IEnumerable<OrderEntry> All(IEnumerable<OrderEntry> entries) => entries.SelectMany(e => new[] { e }.Concat(All(e.Children)));
}
