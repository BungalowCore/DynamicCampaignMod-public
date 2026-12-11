using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;

// (Package N playtest fixes, batch A) The battle viewer's speed
// kept (F1), ships 3x on the map (F5), no "Bases · victory" in the top bar (F7), new games on war will only (F8), the war will's starts per
// campaign and pressure at 100 (F9), no At sea tab in Logistics (F12), the Bases list in a fixed order (F15), the hull-name warnings in
// one line (F19), the Shipyard's detail kept in view (F20; 0.25.1 TEST G4: by a scrolling catalogue). (F6, the chart by the hour: WarWillViewTests.)
internal static class TestBuildFeedbackTests
{
    private static string Repo => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", ".."));
    private static string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { Repo, "src" }.Concat(path).ToArray()));

    // ---- F1 ----

    // The options' field as ModOptions has it (Game/Session: Unity's, not compiled here), for Newtonsoft's round trip.
    private sealed class ViewerOptions
    {
        public double ViewerSpeed = 1;
    }

    // The speed picked is kept in the options (an older file without it: x1), read back as one of the playing speeds (x1, x2, x4; anything
    // else x1), applied as the viewer opens and saved as the player picks one (not by pausing).
    public static void TheViewerSpeedIsKept()
    {
        Assert.True(BattleViewer.PlayingSpeed(4) == 4 && BattleViewer.PlayingSpeed(2) == 2 && BattleViewer.PlayingSpeed(1) == 1, "x1, x2, x4 kept");
        Assert.True(BattleViewer.PlayingSpeed(0) == 1 && BattleViewer.PlayingSpeed(3) == 1 && BattleViewer.PlayingSpeed(-4) == 1 && BattleViewer.PlayingSpeed(double.NaN) == 1,
                    "paused, unknown or broken: x1");
        ViewerOptions back = JsonConvert.DeserializeObject<ViewerOptions>(JsonConvert.SerializeObject(new ViewerOptions { ViewerSpeed = 4 }));
        Assert.True(back.ViewerSpeed == 4 && JsonConvert.DeserializeObject<ViewerOptions>("{\"Version\": 3}").ViewerSpeed == 1, "saved and read back; an older file: x1");
        string options = Source("Game", "Session", "ModOptions.cs"), viewer = Source("UI", "Viewer", "BattleViewerViewModel.cs");
        Assert.True(options.Contains("public double ViewerSpeed = 1;"), "the option, x1 by default");
        Assert.True(viewer.Contains("_lastSpeed = BattleViewer.PlayingSpeed(Game.Session.ModOptions.Current.ViewerSpeed);") && viewer.Contains("Viewer.Speed = _lastSpeed;"),
                    "opened at it");
        int set = viewer.IndexOf("private void SetSpeed(double speed)"), pause = viewer.IndexOf("internal void Pause()");
        Assert.True(set > 0 && pause > set && viewer.Substring(set, pause - set).Contains("options.ViewerSpeed = speed;") && viewer.Substring(set, pause - set).Contains("options.Save();")
                    && !viewer.Substring(pause, 300).Contains("ViewerSpeed"), "saved when picked, not by pausing");
    }

    // ---- F5 ----

    // Ships sail 3x their speed on the map; what was reckoned from the factor follows by itself: the AI's transit and chase limits, the
    // Admiralty's slacks, a ship contact's ages, the lanes' round trips (and formerly the retreat's clearance).
    public static void TheMapFactorsTimingsFollow()
    {
        Assert.True(MapScale.ShipFactor == 3 && Movement.ShipMapFactor == 3, "3x");
        Assert.True(LaneTask.MaxTransitHours == 24 && InterceptTask.MaxHours == 16, $"the AI: transit {LaneTask.MaxTransitHours} h, chase {InterceptTask.MaxHours} h");
        Assert.True(Admiralty.CoverSlackHours == 4 && Admiralty.EscortNeededHours == 2 && Admiralty.ConvoyRunHours == 16, "the Admiralty's slacks");
        Assert.True(SideIntel.FreshHoursOf(ContactKind.Surface) == SideIntel.FreshHours / 3 && SideIntel.FreshHoursOf(ContactKind.Air) == SideIntel.FreshHours, "a ship's contact a third as fresh");
        // ((The retreat capped at 30 nm) Its clearance past contact range, RetreatPastNm, is gone: the firm quiet keeps
        // the groups that fought apart.)
        Assert.True(LaneFlow.MapKnots == Supply.ConvoyKnots * 3, $"the lanes' convoys at {LaneFlow.MapKnots} kn on the map");
    }

    // (F5) An older save's merchant tonnage, set at 6x (LaneState.TonnageAtFactor 0), is doubled once as it loads at
    // 3x: its lanes' round trips doubled, as a new game's pool (the need times its share) did. Loaded again, not again; a new game untouched.
    public static void AnOlderSavesTonnageIsDoubledOnce()
    {
        // (Island by Island: the test fixture has no lanes.)
        CampaignDefinition island = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(island.bounds, TestPaths.Heightmap).Carve(island.straits), island.bounds);
        var catalog = new FixedCatalog();
        var fresh = new CampaignSim(StateFactory.Create(island, catalog), nav, catalog);
        double blue = fresh.State.SeaLanes.TonnageOf("blue"), red = fresh.State.SeaLanes.TonnageOf("red");
        Assert.True(blue > 0 && red > 0 && fresh.State.SeaLanes.TonnageAtFactor == 3, $"a new game: its pool ({blue:0} t) set at 3x");
        new CampaignSim(fresh.State, nav, catalog);
        Assert.True(fresh.State.SeaLanes.TonnageOf("blue") == blue, "a new game loaded: untouched");
        fresh.State.SeaLanes.TonnageAtFactor = 0;
        new CampaignSim(fresh.State, nav, catalog);
        Assert.True(Math.Abs(fresh.State.SeaLanes.TonnageOf("blue") - 2 * blue) < 1e-6 && Math.Abs(fresh.State.SeaLanes.TonnageOf("red") - 2 * red) < 1e-6
                    && fresh.State.SeaLanes.TonnageAtFactor == 3, "an older save: doubled, marked");
        new CampaignSim(fresh.State, nav, catalog);
        Assert.True(Math.Abs(fresh.State.SeaLanes.TonnageOf("blue") - 2 * blue) < 1e-6, "loaded again: once only");
    }

    // ---- F9: the pressure message ----

    // A base and its airfields lost together: the pressure message comes after the change's own and quotes the meter
    // after the whole event (Island by Island's 112: Yokosuka -15 and NAF Atsugi -2, 95), not between them (97).
    public static void ThePressureMessageQuotesTheWholeEvent()
    {
        CampaignDefinition island = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignState s = StateFactory.Create(island, new FixedCatalog(), new StartOptions { NewRules = true, PlayerSideId = "blue" });
        s.WarWill.Will["blue"] = 112;
        WarWill.PlaceTaken(s, new[] { (island.Base("yokosuka"), "blue"), (island.Base("atsugi"), "blue") }, "red");
        List<string> told = s.Messages.Where(m => m.Text.Contains("war will")).Select(m => m.Text).ToList();
        Assert.True(told.Count == 2 && told[0] == "Our war will -56 (Yokosuka lost and NAF Atsugi lost), now 56." && told[1].Contains("our war will is down to 56.")
                    && s.WarWill.PressureReached.Contains("blue"), string.Join(" | ", told));
    }

    // ---- F7 ----

    // The top bar no longer has "Bases 27 · victory 18/40".
    public static void TheTopBarHasNoBasesFigure()
    {
        string xaml = Source("UI", "TopBar", "TopBar.xaml"), model = Source("UI", "TopBar", "TopBarViewModel.cs");
        Assert.True(!xaml.Contains("{Binding Bases}") && !model.Contains("public string Bases") && !model.Contains("victory {held}"), "no Bases figure");
        // ((Rework M1f-3) The v5 bar: the points on the Yard card (with the income), the forces on the At sea card.)
        Assert.True(xaml.Contains("{Binding YardValue}") && model.Contains("Points {points:N0} (+{income} a day)") && xaml.Contains("{Binding AtSeaGroups}")
                    && xaml.Contains("{Binding AtSeaAir}") && xaml.Contains("{Binding OurWill}"), "the others kept");
    }

    // ---- F8 ----

    // A new campaign is war will's: the start screen has no rules choice and the session starts every new game on the new rules. A campaign
    // on the classic rules (conquest) loads classic and stays so through a save; the Victory panel follows the state's rules.
    public static void NewGamesUseWarWillOnly()
    {
        string session = Source("Game", "Session", "CampaignSession.cs"), screen = Source("UI", "Start", "StartScreen.xaml"), model = Source("UI", "Start", "StartScreenViewModel.cs");
        Assert.True(session.Contains("NewRules = true,") && !session.Contains("NewRules = options.NewRules"), "every new game on the new rules");
        Assert.True(!screen.Contains("NewRulesCommand") && !screen.Contains("ClassicRulesCommand") && !model.Contains("ClassicRules") && model.Contains("_options.NewRules = true;"),
                    "no rules choice on the start screen");
        // ((Rework M1d) "War will decides the war ... Options, in the campaign".)
        Assert.True(screen.Contains("{Binding RulesNote}") && model.Contains("War will decides the war") && model.Contains("Options, in the campaign"), "a line says how the war is won");
        string victory = Source("UI", "Strategy", "VictoryPanelViewModel.cs");
        // ((Rework Q1.4) The first tab's War will or Objectives by the state's rules.)
        Assert.True(victory.Contains("_chosen == 0 && _sim.State.NewRules ? Visibility.Visible : Visibility.Collapsed") && victory.Contains("_chosen == 0 && !_sim.State.NewRules ? Visibility.Visible : Visibility.Collapsed"),
                    "the Victory panel by the state's rules");

        // ((Rework P1) A campaign on the classic rules, made so by a test or a tool (StartOptions.NewRules false): the 0.21.1 save this read went
        // with the saves from before the enemy rework, refused now.)
        CampaignState old = TestWorld.NewSim().State;
        string refused;
        Assert.True(!old.NewRules && !WarWill.On(old), "a classic campaign: conquest");
        var header = new CampaignSave.Header { CampaignId = old.Definition.Id, CampaignName = old.Definition.name, Name = "Test", CampaignTime = old.Now, PlayerSideId = old.PlayerSideId };
        CampaignState again = CampaignSave.Read(CampaignSave.Write(old, header), TestWorld.Campaign, out _, out refused);
        Assert.True(again != null && !again.NewRules && again.WarWill.Will.Count == 0 && again.WarWill.Starts.Count == 0, $"saved and loaded again: still conquest ({refused})");
        var catalog = new FixedCatalog();
        CampaignState fresh = StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { NewRules = true });
        CampaignState back = CampaignSave.Read(CampaignSave.Write(fresh, header), TestWorld.Campaign, out _, out refused);
        Assert.True(back != null && back.NewRules && WarWill.On(back) && back.WarWill.Starts.Count == 2, $"a new game saved and loaded: war will ({refused})");
    }

    // ---- F9 ----

    // Each campaign's sides start at their own value (campaign.json "starts"): Island by Island blue 112 / red 180, Red Tide 200 / 200, Hold
    // the Gap blue 160 / red 190; a campaign without them 200 (all doubled, the tutorial's 60 left). Only pressure doubles, to 100; talks stay at 25. Kept in the state when the
    // campaign is made; every meter's top is 400, whatever it started at, and the meters and the chart are drawn 0 to 400.
    // (1.0.1: top 1000, starts scaled x2.5 too) Since: Island by Island 560 / 900, Red Tide and Red Storm Rising 1000 / 1000,
    // Hold the Gap 800 / 950, none in the data 1000; pressure 250 and talks 62.5 (x2.5: the marks where they were on the meter); the top 1000,
    // kept in the state (WarWillState.Top). A campaign begun on 400 (a 1.0 save: its starts kept, no top) keeps 400, pressure 100, talks 25.
    public static void TheWarWillStartsPerCampaign()
    {
        var expected = new Dictionary<string, (double Blue, double Red)>
        {
            ["east_asia_1985"] = (560, 900), ["pacific_1985_red_tide"] = (1000, 1000), ["atlantic_1972_hold_the_gap"] = (800, 950), ["atlantic_1972_red_storm_rising"] = (1000, 1000),
        };
        var catalog = new FixedCatalog();
        foreach (var campaign in expected)
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(campaign.Key));
            WarWillDefinition rules = definition.warWill;
            Assert.True(rules.StartOf("blue") == campaign.Value.Blue && rules.StartOf("red") == campaign.Value.Red, $"{campaign.Key}: {rules.StartOf("blue")} / {rules.StartOf("red")}");
            Assert.True(rules.pressureAt == 100 && rules.talksAt == 25 && rules.termsLead == 10 && rules.wearinessPerDay == 2, $"{campaign.Key}: pressure 100, talks 25, the rest unchanged");
            CampaignState state = StateFactory.Create(definition, catalog, new StartOptions { NewRules = true });
            Assert.True(WarWill.Of(state, "blue") == campaign.Value.Blue && WarWill.Of(state, "red") == campaign.Value.Red
                        && state.WarWill.Starts["blue"] == campaign.Value.Blue && state.WarWill.Starts["red"] == campaign.Value.Red, $"{campaign.Key}: the new game's meters");
            Assert.True(!WarWill.OldScale(state) && WarWill.PressureAt(state) == 100 && WarWill.TalksAt(state) == 25 && WarWill.Scale(state) == 1000 && WarWill.Max == 1000
                        && state.WarWill.Top == 1000, $"{campaign.Key}: scale");
            Assert.True(WarWillView.Marks(state).Select(m => m.Value).SequenceEqual(new double[] { 100, 25, 0 }), $"{campaign.Key}: marks");
        }

        // (None in the data: 1000 each.)
        CampaignDefinition plain = CampaignDefinition.Load(TestPaths.Fixture);
        plain.warWill = new WarWillDefinition();
        Assert.True(plain.warWill.Refused() == null && plain.warWill.start == 1000 && plain.warWill.pressureAt == 100 && plain.warWill.talksAt == 25, "the code's defaults");
        CampaignState two = StateFactory.Create(plain, catalog, new StartOptions { NewRules = true, PlayerSideId = "blue" });
        Assert.True(WarWill.Of(two, "blue") == 1000 && WarWill.Of(two, "red") == 1000, "1000 each");

        // Island by Island: the top, pressure, the meters and the tooltip.
        CampaignDefinition island = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignState s = StateFactory.Create(island, catalog, new StartOptions { NewRules = true, PlayerSideId = "blue" });
        Assert.True(Math.Abs(WarWillView.Share(s, "blue") - 560.0 / 1000) < 1e-9 && Math.Abs(WarWillView.Share(s, "red") - 900.0 / 1000) < 1e-9 && WarWillView.At(s, 250) == 0.25,
                    "one scale, 0 to 1000");
        WarWill.TestShift(s, "blue", 10);
        Assert.True(WarWill.Of(s, "blue") == 570, "above its start: 570");
        WarWill.TestShift(s, "red", 150);
        Assert.True(WarWill.Of(s, "red") == 1000 && WarWillView.Share(s, "red") == 1, "1000 at most");
        WarWill.TestSet(s, "blue", 101);
        Assert.True(!s.WarWill.PressureReached.Contains("blue"), "101: no pressure yet");
        WarWill.TestSet(s, "blue", 100);
        Assert.True(s.WarWill.PressureReached.Contains("blue") && s.Messages.Any(m => m.Text.Contains("talks open if it falls to 25")), "100: pressure, talks at 25");
        Assert.True(WarWillView.Tip(s).Contains("from 560 and 900 at the start") &&WarWillView.Tip(s).Contains("pressure at 100, talks at 25"), WarWillView.Tip(s));
        WarWill.TestSet(s, "red", 0);
        string end = WarPapers.End(s).Text();
        Assert.True(s.Decided && end.Contains("Ours at the end: 100. The enemy's: 0."), end);

        // (1.0.1) A campaign begun on 400 (a 1.0 save: its starts kept, no top): 400 at most, pressure 100, talks 25, as it had.
        CampaignState was = StateFactory.Create(island, catalog, new StartOptions { NewRules = true, PlayerSideId = "blue" });
        was.WarWill.Top = 0;
        was.WarWill.Starts["blue"] = was.WarWill.Will["blue"] = 224;
        was.WarWill.Starts["red"] = was.WarWill.Will["red"] = 360;
        Assert.True(!WarWill.OldScale(was) && WarWill.Scale(was) == 400 && WarWill.PressureAt(was) == 100 && WarWill.TalksAt(was) == 25
                    && WarWillView.Marks(was).Select(m => m.Value).SequenceEqual(new double[] { 100, 25, 0 }) && Math.Abs(WarWillView.Share(was, "blue") - 224.0 / 400) < 1e-9,
                    "a 1.0 save keeps its 400 scale and marks");
        WarWill.TestShift(was, "red", 50);
        Assert.True(WarWill.Of(was, "red") == 400, "400 at most");
        WarWill.TestSet(was, "blue", 100);
        Assert.True(was.WarWill.PressureReached.Contains("blue") && was.Messages.Any(m => m.Text.Contains("talks open if it falls to 25")), "100: pressure, talks at 25");
        // (Saved and loaded: the top kept; a save written without it (1.0) loads on 400.)
        var saveHeader = new CampaignSave.Header { CampaignId = island.Id, CampaignName = island.name, Name = "Test", CampaignTime = s.Now, PlayerSideId = "blue" };
        CampaignState fresh = StateFactory.Create(island, catalog, new StartOptions { NewRules = true, PlayerSideId = "blue" });
        string json = CampaignSave.Write(fresh, saveHeader);
        CampaignState kept = CampaignSave.Read(json, island, out _, out string why);
        Assert.True(kept != null && kept.WarWill.Top == 1000 && WarWill.Scale(kept) == 1000, $"a 1.0.1 save keeps 1000 ({why})");
        string without = System.Text.RegularExpressions.Regex.Replace(json, "\"Top\"\\s*:\\s*1000(\\.0)?\\s*,?", "");
        CampaignState older = CampaignSave.Read(without, island, out _, out why);
        // (Its marks come from its starts against the campaign's, here today's own (1): only the scale is
        // checked; the marks of a real 1.0 save, 0.4 of its starts, in ACampaignWrittenFor400KeepsItsMarks.)
        Assert.True(older != null && older.WarWill.Top == 0 && WarWill.Scale(older) == 400, $"a save without the top: 400 ({why})");

        // An older save, on the old scale: 100 at the start, pressure at 50, as it was.
        CampaignState old = StateFactory.Create(island, catalog, new StartOptions { NewRules = true, PlayerSideId = "blue" });
        old.WarWill.Starts.Clear();
        old.WarWill.Will["blue"] = 80;
        old.WarWill.Will["red"] = 90;
        Assert.True(WarWill.OldScale(old) && WarWill.StartOf(old, "blue") == 100 && WarWill.PressureAt(old) == 50 && WarWill.Scale(old) == 100, "the old scale kept");
        WarWill.TestShift(old, "blue", 40);
        Assert.True(WarWill.Of(old, "blue") == 100 && !old.WarWill.PressureReached.Contains("blue"), "its meters still 100 at most, no pressure at 80");
        WarWill.TestSet(old, "red", 50);
        Assert.True(old.WarWill.PressureReached.Contains("red"), "pressure at 50");

        // The data refused: a start of 0, pressure at or above a side's start.
        var bad = new WarWillDefinition();
        bad.starts["blue"] = 0;
        Assert.True(bad.Refused() != null, "a start of 0 refused");
        var low = new WarWillDefinition();
        low.starts["blue"] = 90;
        Assert.True(low.Refused() != null && low.Refused().Contains("pressure below every start"), "pressure above a start refused");
        // (1.0.1: the top 1000, pressure 250: a start above 1000 refused, the stranger's 600 above pressure.)
        var high = new WarWillDefinition();
        high.starts["blue"] = 1001;
        Assert.True(high.Refused() != null, "a start above 1000 refused");
        // (`starts` names only the campaign's sides; pressure and talks are not bounded by the points' 100.)
        var stranger = new WarWillDefinition();
        stranger.starts["green"] = 600;
        Assert.True(stranger.Refused(new[] { "blue", "red" }) is string named && named.Contains("\"green\"") && stranger.Refused() == null, "an unknown side refused");
        var raised = new WarWillDefinition { pressureAt = 150, talksAt = 110, start = 200 };
        Assert.True(raised.Refused(new[] { "blue", "red" }) == null, $"pressure 150, talks 110 under starts of 200: fine ({raised.Refused()})");
    }

    // (1.0.1, the war will's scale: campaigns written for 1.0) A campaign.json with starts of 400 or less that
    // leaves pressure and talks out keeps 1.0's 100 and 25 and still passes; one starting higher the new 250 and 62.5. The marks of a save come
    // from its own starts against the campaign's: a 1.0 save of such a campaign (its json never changed) its own 100 and 25 on 400; a new game
    // of it on 1000 with them too (a campaign is never scaled).
    public static void ACampaignWrittenFor400KeepsItsMarks()
    {
        WarWillDefinition old = JsonConvert.DeserializeObject<WarWillDefinition>("{\"start\": 300, \"starts\": {\"blue\": 250}}");
        Assert.True(old.pressureAt == 100 && old.talksAt == 25 && old.Refused(new[] { "blue", "red" }) == null, $"1.0's marks: {old.pressureAt} / {old.talksAt} ({old.Refused()})");
        WarWillDefinition high = JsonConvert.DeserializeObject<WarWillDefinition>("{\"start\": 900}");
        Assert.True(high.pressureAt == 100 && high.talksAt == 25 && high.Refused() == null, "starting above 400: 100 and 25 too");
        WarWillDefinition given = JsonConvert.DeserializeObject<WarWillDefinition>("{\"start\": 300, \"pressureAt\": 120, \"talksAt\": 30}");
        Assert.True(given.pressureAt == 120 && given.talksAt == 30, "given: as given");

        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        campaign.warWill = JsonConvert.DeserializeObject<WarWillDefinition>("{\"start\": 400, \"starts\": {\"blue\": 224, \"red\": 360}}");
        CampaignState fresh = StateFactory.Create(campaign, new FixedCatalog(), new StartOptions { NewRules = true, PlayerSideId = "blue" });
        Assert.True(WarWill.Scale(fresh) == 1000 && WarWill.PressureAt(fresh) == 100 && WarWill.TalksAt(fresh) == 25 && WarWill.Of(fresh, "blue") == 224,
                    "a new game of it: on 1000, its own starts and marks");
        fresh.WarWill.Top = 0;
        Assert.True(WarWill.Scale(fresh) == 400 && WarWill.PressureAt(fresh) == 100 && WarWill.TalksAt(fresh) == 25, "its 1.0 save: on 400, its own marks (not 40 and 10)");
        // (A shipped campaign's 1.0 save: its starts 0.4 of today's, the marks with them, at least 0.4 and at most 1.)
        CampaignDefinition shipped = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        CampaignState was = StateFactory.Create(shipped, new FixedCatalog(), new StartOptions { NewRules = true, PlayerSideId = "blue" });
        was.WarWill.Top = 0;
        was.WarWill.Starts["blue"] = 224;
        was.WarWill.Starts["red"] = 360;
        Assert.True(WarWill.TalksAt(was) == 25 && WarWill.PressureAt(was) == 100, "a shipped campaign's 1.0 save: 25 and 100");
        was.WarWill.Starts["blue"] = was.WarWill.Starts["red"] = 10;
        Assert.True(Math.Abs(WarWill.TalksAt(was) - 25) < 1e-9, "never below 0.4");
        // (A campaign made on 1000 (its top kept): the campaign's marks, whatever its starts.)
        CampaignState made = StateFactory.Create(shipped, new FixedCatalog(), new StartOptions { NewRules = true, PlayerSideId = "blue" });
        made.WarWill.Starts["blue"] = made.WarWill.Starts["red"] = 400;
        Assert.True(made.WarWill.Top == 1000 && WarWill.TalksAt(made) == 25 && WarWill.PressureAt(made) == 100, "made on 1000: 25 and 100");
        // (The Guide's top, starts, pressure and talks are the loaded campaign's (the save's scale), else the campaign's.)
        string guide = GuideText.Code();
        Assert.True(!guide.Contains("Num(WarWillDefinition.Most)") && !guide.Contains("Num(Core.Data.WarWillDefinition.Most)") && !guide.Contains("w.talksAt")
                    && !guide.Contains("w.pressureAt") && !guide.Contains("warWill.talksAt)}") && guide.Contains("Core.Sim.WarWill.TalksAt(_state)")
                    && guide.Contains("Core.Sim.WarWill.Scale(_state)") && guide.Contains("Core.Sim.WarWill.StartOf(_state, side)"), "the Guide reads the save's");
    }

    // ---- F12 ----

    // The Logistics panel has no At sea tab: the named convoys stay on the map with their orders.
    public static void LogisticsHasNoAtSeaTab()
    {
        // ((Rework Q1.0) The Logistics panel a full window of its own.)
        string model = Source("UI", "Strategy", "ConvoysViewModel.cs"), bar = Source("UI", "Strategy", "Panels", "LogisticsWindow.xaml");
        Assert.True(!model.Contains("(\"At sea\"") && !model.Contains("AtSeaTab") && !model.Contains("class ConvoyCard") && model.Contains("public PanelTab NeedsTab => Tabs[4];"),
                    "no At sea tab, Fleet needs the fifth");
        Assert.True(!bar.Contains("AtSeaTab") && !bar.Contains("{Binding NoConvoysVisibility}") && !bar.Contains("{Binding RerouteCommand}"), "nor its page");
    }

    // ---- F15 ----

    // The Bases tab's order: by group (lane-supplied, airfields drawing from their port, depots), then by name; a priority changed, or a base
    // fuller, moves nothing.
    public static void TheBasesListKeepsItsOrder()
    {
        CampaignState state = StateFactory.Create(TestWorld.Campaign, new FixedCatalog());
        List<BaseDefinition> ours = state.Definition.bases.Where(b => state.OwnerOf(b.id) == "blue").ToList();
        int Group(BaseDefinition b) => state.IsDepot(b) ? 2 : b.kind == BaseKind.AirBase && b.port != null ? 1 : 0;
        List<string> before = SupplyOrder.Fixed(ours, Group).Select(b => b.id).ToList();
        foreach (BaseDefinition b in ours.Take(5))
            state.SupplyPriorities[b.id] = SupplyPriority.High;
        state.StockOf(ours.Last().id).ShipFuelT = 0;
        List<string> after = SupplyOrder.Fixed(ours, Group).Select(b => b.id).ToList();
        Assert.True(before.SequenceEqual(after), "the same order after the priorities changed");
        List<BaseDefinition> shown = SupplyOrder.Fixed(ours, Group);
        for (int i = 1; i < shown.Count; i++)
            Assert.True(Group(shown[i - 1]) < Group(shown[i]) || Group(shown[i - 1]) == Group(shown[i]) && string.Compare(shown[i - 1].name, shown[i].name, StringComparison.InvariantCulture) <= 0,
                        $"{shown[i - 1].name} before {shown[i].name}");
        string model = Source("UI", "Strategy", "ConvoysViewModel.cs");
        Assert.True(model.Contains("List<BaseDefinition> shownBases = SupplyOrder.Fixed(bases, Order);") && !model.Contains("ThenByDescending(b => Order(b) == 0 ? state.PriorityOf(b.id)"),
                    "the panel lists them so");
    }

    // ---- F19 ----

    // The ships campaign.json names with no hull in the game: one line with their count and the first five; none, no line; each in the
    // debug log.
    public static void TheHullNameWarningsFoldIntoOneLine()
    {
        Assert.True(HullNames.RenamedSummary(new List<string>()) == null && HullNames.RenamedSummary(null) == null, "none: no line");
        Assert.True(HullNames.RenamedSummary(new List<string> { "USS Midway (usn_cv_kitty_hawk)" })
                    == "campaign.json names 1 ship the game has no hull of (USS Midway (usn_cv_kitty_hawk)): each sails as its class's default hull under that name.",
                    HullNames.RenamedSummary(new List<string> { "USS Midway (usn_cv_kitty_hawk)" }));
        List<string> many = Enumerable.Range(1, 7).Select(i => $"Ship {i} (unit_{i})").ToList();
        string line = HullNames.RenamedSummary(many);
        Assert.True(line.StartsWith("campaign.json names 7 ships the game has no hull of (Ship 1 (unit_1), Ship 2 (unit_2), Ship 3 (unit_3), Ship 4 (unit_4), Ship 5 (unit_5) and 2 more)")
                    && !line.Contains("Ship 6"), line);
        string session = Source("Game", "Session", "CampaignSession.cs");
        Assert.True(session.Contains("if (HullNames.RenamedSummary(renamedShips) is string renamedLine)") && session.Contains("Plugin.Log.LogWarning(renamedLine);")
                    && session.Contains("Plugin.Log.LogDebug($\"campaign.json names {renamed}: the game has no hull of that name"), "one warning, each at the debug level");
    }

    // ---- F20 ----

    // ((0.25.1 TEST G4: only the catalogue scrolls) The Shipyard outside the panels' PanelScroll, in a panel of its own height: its
    // catalogue in a ScrollViewer of its own, the header and the column beside it (the class chosen, Order, the requisitions) fixed; no
    // per-frame hack moving that column any more.) ((Rework Q1.0) The Shipyard a full window of its own (Panels/ShipyardWindow.xaml): no
    // scroll round its body, the catalogue's its own.)
    public static void TheShipyardDetailStaysInView()
    {
        string bar = Source("UI", "Strategy", "Panels", "ShipyardWindow.xaml"), ui = Source("UI", "CampaignUI.cs");
        int header = bar.IndexOf("x:Name=\"ShipyardHeader\""), scroll = bar.IndexOf("<ScrollViewer x:Name=\"ShipyardScroll\""),
            list = bar.IndexOf("<StackPanel x:Name=\"ShipyardList\">"), side = bar.IndexOf("<StackPanel x:Name=\"ShipyardSide\">");
        Assert.True(header > 0 && bar.LastIndexOf("<ScrollViewer", header) < 0 && !Source("UI", "Strategy", "StrategyBar.xaml").Contains("ShipyardVisibility"),
                    "the Shipyard's body in no scroll of the window's");
        Assert.True(scroll > header && list > scroll && side > list && bar.LastIndexOf("</ScrollViewer>", side) > list, "the catalogue in its own ScrollViewer, the column beside it outside it");
        Assert.True(!ui.Contains("PinShipyardDetail") && !ui.Contains("\"Shipyard detail\"") && !bar.Substring(side, 200).Contains("TranslateTransform"),
                    "no per-frame move of the column any more");
        Assert.True(ui.Contains("(window?.FindName(\"ShipyardScroll\") as ScrollViewer)?.ScrollToTop();"), "back to its top when another tab is shown");
    }
}
