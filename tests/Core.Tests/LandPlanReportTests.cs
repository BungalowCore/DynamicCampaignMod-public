using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// (Front AI FA7) What the fronts are going for, on the map: the enemy's only as the graded reports have it, ours always and exactly.
internal static class LandPlanReportTests
{
    private const string Blue = "blue", Red = "red";

    // East Asia's Korea alone, one land hour gone, nobody's plans left standing; the player blue. ((The new start) `oldLine`:
    // without the painted start cells, Korea's one line across the peninsula, which the fingers carved along it need.)
    private static (CampaignState State, LandFronts Land, IntelReports Intel) War(bool oldLine = false)
    {
        CampaignDefinition unpainted = null;
        if (oldLine)
        {
            unpainted = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            unpainted.landWar.startCells.Clear();
        }
        CampaignState state = oldLine ? StateFactory.Create(unpainted, new FixedCatalog(), new StartOptions { NewRules = true }) : LandFrontTests.NewState("east_asia_1985");
        var names = new HashSet<string>(state.Definition.Region("korea").divisions.Select(d => d.name));
        state.Fronts.Divisions.RemoveAll(d => !names.Contains(d.Name));
        LandCombatTests.NoOpening(state);
        foreach (FrontReinforcementDefinition entry in state.Definition.Regions.SelectMany(r => r.reinforcements).Concat(state.Definition.landWar.pools))
            state.Fronts.Reinforcements[entry.name] = new FrontReinforcementState { Arrived = entry.count };
        LandCombatTests.NoProduction(state);
        LandFronts land = LandFrontTests.LandOf(state);
        land.Update();
        Assert.True(state.PlayerSideId == Blue, state.PlayerSideId);
        foreach (string side in new[] { Red, Blue })
        {
            FrontSideState standing = state.Fronts.Front("korea").SideOf(side);
            standing.Objective = null;
            standing.Pincer = null;
        }
        return (state, land, new IntelReports(state, new FixedCatalog(), null) { Fronts = land });
    }

    private static FrontSideState Standing(CampaignState state, string side) => state.Fronts.Front("korea").SideOf(side);

    private static byte Index(LandFronts land, string side) => (byte)land.SideIndex(side);

    private static IEnumerable<LandCell> Korea(LandFronts land, string side) =>
        land.Map.Cells.Where(c => land.FrontOf(c) == "korea" && land.Owner[c.Index] == Index(land, side));

    // A cell of `side`'s in Korea on the line with the other's.
    private static LandCell Aim(LandFronts land, string side, string other, int skip = 0) =>
        Korea(land, side).Where(c => land.Contact[c.Index]).OrderBy(c => c.Index).Skip(skip).First();

    // A two-cell corridor on `victim`'s side of the line, its arms' ground `attacker`'s.
    private static List<string> Corridor(LandFronts land, string victim, string attacker)
    {
        foreach (LandCell a in Korea(land, victim).Where(c => land.Contact[c.Index]).OrderBy(c => c.Index))
            foreach (int n in land.Next[a.Index])
                if (land.Owner[n] == Index(land, victim) && land.Contact[n])
                {
                    var corridor = new List<string> { a.Id, land.Map.Cells[n].Id };
                    if (LandPlans.PincerArms(land, corridor, Index(land, attacker), out _) != null)
                        return corridor;
                }
        throw new InvalidOperationException("no corridor on the line");
    }

    // A wrong report's odds and the chance a plan is learnt of, for a test's while.
    private static void With(double chance, double? wrong, Action body)
    {
        double before = IntelReports.LandPlanChance;
        double[] odds = IntelReports.WrongByBand.ToArray();
        IntelReports.LandPlanChance = chance;
        IntelReports.LandPlanAtOnce = true;
        if (wrong.HasValue)
            for (int i = 0; i < odds.Length; i++)
                IntelReports.WrongByBand[i] = wrong.Value;
        try
        {
            body();
        }
        finally
        {
            IntelReports.LandPlanChance = before;
            IntelReports.LandPlanAtOnce = false;
            odds.CopyTo(IntelReports.WrongByBand, 0);
        }
    }

    private static SideReports Book(CampaignState state) => state.IntelReports.Of(Blue);

    private static List<IntelReport> Told(CampaignState state) => Book(state).Reports.Where(r => r.Kind == ReportKind.LandOffensive).ToList();

    private static void Forget(CampaignState state) => state.IntelReports = new ReportBook();

    private static List<LandPlanArrow> Ours(CampaignState state, LandFronts land) => LandPlans.Arrows(state, land, Blue).Where(a => a.Ours).ToList();

    private static List<LandPlanArrow> Theirs(CampaignState state, LandFronts land) => LandPlans.Arrows(state, land, Blue).Where(a => !a.Ours).ToList();

    private static bool Near(GeoPoint a, GeoPoint b) => GeoPoint.DistanceNm(a, b) < 0.01;

    // --- Rule 1: a graded report, when rolled --------------------------------------------------------------------------------------------------

    // (Rule1) Nothing is told until the roll says so; a plan is weighed once a day, and again the next.
    public static void AReportComesOnlyWhenRolled()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        With(0, null, () =>
        {
            intel.LandPlanWarnings(Blue, Red);
            Assert.True(Told(state).Count == 0 && Book(state).LandPlans.Count == 0 && Theirs(state, land).Count == 0, "no roll, no report, no arrow");
        });
        With(1, null, () =>
        {
            Forget(state);
            intel.LandPlanWarnings(Blue, Red);
            Assert.True(Told(state).Count == 1, "rolled: a report");
            intel.LandPlanWarnings(Blue, Red);
            Assert.True(Told(state).Count == 1, "the same day: weighed once");
            state.Now = state.Now.AddDays(1);
            intel.LandPlanWarnings(Blue, Red);
            Assert.True(Told(state).Count == 2, "the next day: weighed again");
        });
        // Over many games the plain chance.
        int made = 0;
        With(IntelReports.LandPlanChance, null, () =>
        {
            for (int seed = 1; seed <= 400; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                intel.LandPlanWarnings(Blue, Red);
                made += Told(state).Count;
            }
        });
        Console.WriteLine($"    {made} of 400 learnt at {IntelReports.LandPlanChance}");
        Assert.True(Math.Abs(made / 400.0 - IntelReports.LandPlanChance) < 0.1, $"{made} of 400");
    }

    // (Rule1, the game's usual odds) Wrong at its band's WrongByBand, then another place of ours, the arrow going there; a right report names the real place.
    public static void AWrongReportNamesAnotherPlace()
    {
        var (state, land, intel) = War();
        LandCell real = Aim(land, Blue, Red);
        string realName = LandPlans.PlaceOf(state, land, real);
        Standing(state, Red).Objective = real.Id;
        var byBand = new int[6];
        var wrongByBand = new int[6];
        With(1, null, () =>
        {
            for (int seed = 1; seed <= 3000; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                intel.LandPlanWarnings(Blue, Red);
                IntelReport report = Told(state).SingleOrDefault();
                if (report == null)
                    continue;
                byBand[report.Band]++;
                wrongByBand[report.Band] += report.Wrong ? 1 : 0;
                LandPlanArrow arrow = Theirs(state, land).Single();
                if (report.Wrong)
                {
                    Assert.True(report.Place != realName && GeoPoint.DistanceNm(arrow.Target, real.Centre) >= IntelReports.LandWrongFarNm, $"wrong: {report.Text}");
                    LandCell named = land.Map.NearestCell(arrow.Target.Lat, arrow.Target.Lon, 15);
                    Assert.True(named != null && land.Owner[named.Index] == Index(land, Blue), "somewhere of ours");
                }
                else
                    Assert.True(report.Place == realName && Near(arrow.Target, real.Centre), $"right: {report.Text}");
            }
        });
        for (int band = 0; band < 6; band++)
            Console.WriteLine($"    band {band}: {wrongByBand[band]} wrong of {byBand[band]} ({IntelReports.WrongByBand[band]:P0})");
        for (int band = 0; band < 6; band++)
            if (byBand[band] > 100)
                Assert.True(Math.Abs((double)wrongByBand[band] / byBand[band] - IntelReports.WrongByBand[band]) < 0.08, $"band {band}");
    }

    // ((The landing warnings' rule) Its wording never says which it is: a wrong report's sentence is built as a right one's.)
    public static void TheWordingDoesNotTellAWrongReport()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        string Shape(IntelReport r) => r.Text.Replace(r.Place, "X").Split(new[] { "expected" }, StringSplitOptions.None)[0];
        var right = new HashSet<string>();
        var wrong = new HashSet<string>();
        With(1, 0.5, () =>
        {
            for (int seed = 1; seed <= 800; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                intel.LandPlanWarnings(Blue, Red);
                foreach (IntelReport r in Told(state))
                    (r.Wrong ? wrong : right).Add(Shape(r));
            }
        });
        Assert.True(right.SetEquals(wrong), $"right: {string.Join(" | ", right)}; wrong: {string.Join(" | ", wrong)}");
    }

    // --- The arrow from the report, never the truth ----------------------------------------------------------------------------------------------

    // (Rule1) No report: nothing, whatever the enemy really plans.
    public static void AnEnemyPlanWithNoReportShowsNothing()
    {
        var (state, land, _) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        Standing(state, Red).Pincer = Corridor(land, Blue, Red);
        Assert.True(Theirs(state, land).Count == 0, "no arrow of theirs");
    }

    // (Rule1) The real plan changed or dropped after the report: the arrow stays where the report put it, and what it says stays.
    public static void TheArrowComesFromTheReportNotTheTruth()
    {
        var (state, land, intel) = War();
        LandCell first = Aim(land, Blue, Red), other = Aim(land, Blue, Red, 5);
        Standing(state, Red).Objective = first.Id;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        LandPlanArrow before = Theirs(state, land).Single();
        Assert.True(Near(before.Target, first.Centre), "the report's place");
        string text = before.Words, title = before.Title;
        GeoPoint from = before.Arms[0].From;
        Standing(state, Red).Objective = other.Id;
        Assert.True(Theirs(state, land).Single() is LandPlanArrow changed && Near(changed.Target, first.Centre) && changed.Words == text && changed.Title == title && Near(changed.Arms[0].From, from), "changed: stays");
        Standing(state, Red).Objective = null;
        Assert.True(Near(Theirs(state, land).Single().Target, first.Centre), "dropped: stays");
        // (The line moving under it moves nothing either.)
        land.SetOwner(land.Map.Cells[land.Next[land.Map.NearestCell(from.Lat, from.Lon, 15).Index].First()], Red);
        Assert.True(Near(Theirs(state, land).Single().Arms[0].From, from), "the line moved: stays");
    }

    // (Rule3) A new report naming the same plan restarts its age, its grade the new report's, first reported kept.
    public static void AConfirmationRestartsTheAge()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        DateTime first = state.Now;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        state.Now = state.Now.AddHours(30);
        Assert.True(Theirs(state, land).Single().AgeHours == 30, "aged");
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        Assert.True(Told(state).Count == 2 && Book(state).LandPlans.Count == 1, "one arrow, two reports");
        LandPlanArrow arrow = Theirs(state, land).Single();
        LandPlanMark mark = Book(state).LandPlans.Single();
        IntelReport latest = Told(state).Last();
        Assert.True(arrow.AgeHours == 0 && arrow.Opacity == 1 && mark.Confirmed == state.Now && mark.First == first, $"{arrow.AgeHours} h");
        Assert.True(arrow.Grade == latest.Grade && arrow.ReportId == latest.Id, $"{arrow.Grade} / {latest.Grade}");
        Assert.True(arrow.Facts.Single(f => f.Key == "Last confirmed").Value.Contains("first reported"), "said so in its tip");
    }

    // (Rule3) It fades in whole hours over 48 h, then is gone, from the book too at the next hour's look.
    public static void AnArrowFadesOutOverFortyEightHours()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        Standing(state, Red).Objective = null;
        DateTime at = state.Now;
        double Fade(double hours)
        {
            state.Now = at.AddHours(hours);
            List<LandPlanArrow> arrows = Theirs(state, land);
            return arrows.Count == 0 ? -1 : arrows.Single().Opacity;
        }
        Assert.True(Fade(0) == 1 && Fade(0.9) == 1 && Math.Abs(Fade(24) - 0.5) < 1e-9 && Math.Abs(Fade(24.5) - 0.5) < 1e-9, "by the hour");
        Assert.True(Fade(47.9) > 0 && Fade(48) == -1 && Fade(60) == -1, "gone at 48 h");
        state.Now = at.AddHours(47);
        Assert.True(Book(state).LandPlans.Count == 1, "still held");
        state.Now = at.AddHours(48);
        int revision = state.IntelReports.Revision;
        intel.LandPlanWarnings(Blue, Red);
        Assert.True(Book(state).LandPlans.Count == 0 && state.IntelReports.Revision > revision, "dropped, and told to whoever draws it");
    }

    // (Rule3) A low grade is drawn doubtful and says so; a high one not. Ours never.
    public static void LowGradesAreDoubtful()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        var low = new List<LandPlanArrow>();
        var high = new List<LandPlanArrow>();
        With(1, null, () =>
        {
            for (int seed = 1; seed <= 300; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                intel.LandPlanWarnings(Blue, Red);
                LandPlanArrow arrow = Theirs(state, land).SingleOrDefault();
                if (arrow != null)
                    (Book(state).LandPlans.Single().Band >= 3 ? low : high).Add(arrow);
            }
        });
        Assert.True(low.Count > 10 && low.All(a => a.Doubtful && a.Unconfirmed && a.Title.EndsWith("?") && a.Foot.Contains("deception")), $"{low.Count} low");
        Assert.True(high.Count > 10 && high.All(a => !a.Doubtful && !a.Unconfirmed), $"{high.Count} high");
    }

    // (Rule2) A pincer: two arrows closing on the neck, the corridor's place; the enemy's from the report.
    public static void APincerIsTwoArrowsClosingOnTheNeck()
    {
        var (state, land, intel) = War();
        List<string> corridor = Corridor(land, Blue, Red);
        Standing(state, Red).Pincer = corridor;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        LandPlanArrow arrow = Theirs(state, land).Single();
        IntelReport report = Told(state).Single();
        Assert.True(arrow.Kind == LandPlanKind.Pincer && arrow.Arms.Count == 2, $"{arrow.Arms.Count} arms");
        Assert.True(Near(arrow.Arms[0].To, arrow.Arms[1].To) && !Near(arrow.Arms[0].From, arrow.Arms[1].From) && Near(arrow.Arms[0].To, arrow.Target), "closing on the same neck, from apart");
        Assert.True(report.LandPlan == LandPlanKind.Pincer && report.Text.Contains("pincer") && arrow.Title.Contains("pincers"), report.Text);
    }

    // A wrong pincer is two arrows on another place, or, the line wrapping our ground nowhere else, a wrong objective, one arrow; never no report for want of a bulge: the odds hold.
    public static void AWrongPincerClosesOnAnotherPlaceOrIsAnObjective()
    {
        var (state, land, intel) = War();
        List<string> corridor = Corridor(land, Blue, Red);
        Standing(state, Red).Pincer = corridor;
        int pincers = 0, objectives = 0;
        With(1, 1, () =>
        {
            for (int seed = 1; seed <= 40; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                intel.LandPlanWarnings(Blue, Red);
                LandPlanArrow arrow = Theirs(state, land).Single();
                IntelReport report = Told(state).Single();
                Assert.True(arrow.Kind == report.LandPlan && arrow.Arms.Count == (arrow.Kind == LandPlanKind.Pincer ? 2 : 1) && arrow.Kind != LandPlanKind.Relief, $"{arrow.Kind}, {arrow.Arms.Count} arms");
                Assert.True(GeoPoint.DistanceNm(arrow.Target, land.Map.Cell(corridor[0]).Centre) >= IntelReports.LandWrongFarNm - 15, "away from the real neck");
                _ = arrow.Kind == LandPlanKind.Pincer ? pincers++ : objectives++;
            }
        });
        Console.WriteLine($"    of 40 wrong: {pincers} pincers, {objectives} objectives");
        Assert.True(pincers + objectives == 40, "every one told");
    }

    // A right pincer known by what it draws, as a wrong one is: an arm's advance moving its head makes a new arrow, the old one fading out, never the same arrow's head moving.
    public static void APincersHeadMovingIsANewArrow()
    {
        var (state, land, intel) = War();
        List<string> corridor = Corridor(land, Blue, Red);
        Standing(state, Red).Pincer = corridor;
        With(1, 0, () =>
        {
            intel.LandPlanWarnings(Blue, Red);
            GeoPoint first = Book(state).LandPlans.Single().Target;
            land.SetOwner(land.Map.Cell(corridor[0]), Red);
            state.Now = state.Now.AddDays(1);
            intel.LandPlanWarnings(Blue, Red);
            Assert.True(Book(state).LandPlans.Count == 2 && Near(Book(state).LandPlans[0].Target, first) && !Near(Book(state).LandPlans[1].Target, first), $"{Book(state).LandPlans.Count} marks");
        });
    }

    // (Rule2) A pocket's breakout is never told of; only a standing objective or pincer.
    public static void ABreakoutIsNotReported()
    {
        var (state, land, intel) = War();
        state.Fronts.Breakouts.Add(new Breakout { SideId = Red });
        state.Fronts.Breakouts[0].Ways.Add(new BreakoutWay { Home = Korea(land, Red).First().Id });
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        Assert.True(Told(state).Count == 0 && Theirs(state, land).Count == 0, "nothing told");
    }

    // --- Ours, always ------------------------------------------------------------------------------------------------------------------------

    // (Rule4) Our objective and pincers: drawn with no report, exact, following the plan.
    public static void OurOwnPlansAreShownExactly()
    {
        var (state, land, _) = War();
        LandCell target = Aim(land, Red, Blue), next = Aim(land, Red, Blue, 3);
        Standing(state, Blue).Objective = target.Id;
        LandPlanArrow arrow = Ours(state, land).Single();
        Assert.True(arrow.Kind == LandPlanKind.Objective && arrow.Label == "OBJECTIVE" && arrow.Grade == null && Near(arrow.Target, target.Centre) && arrow.Opacity == 1 && !arrow.Doubtful, "our objective");
        LandCell from = land.Map.NearestCell(arrow.Arms[0].From.Lat, arrow.Arms[0].From.Lon, 15);
        Assert.True(land.Owner[from.Index] == Index(land, Blue) && land.Contact[from.Index], "from our line");
        Assert.True(arrow.Foot.Contains("as ordered") && arrow.ReportId == 0 && state.IntelReports.Of(Blue).Reports.Count == 0, "no report behind it");
        Standing(state, Blue).Objective = next.Id;
        Assert.True(Near(Ours(state, land).Single().Target, next.Centre), "follows the plan at once");
        Standing(state, Blue).Objective = null;
        Assert.True(Ours(state, land).Count == 0, "gone with it");
        Standing(state, Blue).Pincer = Corridor(land, Red, Blue);
        LandPlanArrow pincer = Ours(state, land).Single();
        Assert.True(pincer.Kind == LandPlanKind.Pincer && pincer.Arms.Count == 2 && pincer.Label == "PINCERS", "our pincers");
    }

    // (Rule4) A pocket of ours with the front going for its way out: the relief drawn, from our ground to the pocket's door on the way out.
    public static void OurReliefIsDrawn()
    {
        var (state, land, _) = War();
        byte me = Index(land, Blue);
        var from = new Dictionary<int, int>();
        var queue = new Queue<int>();
        foreach (LandCell cell in land.Map.Cells.Where(c => land.Owner[c.Index] == me && !land.CutOff(c.Index, me)))
        {
            from[cell.Index] = 0;
            queue.Enqueue(cell.Index);
        }
        while (queue.Count > 0)
        {
            int at = queue.Dequeue();
            foreach (int next in land.Next[at])
                if (land.Owner[next] != me && land.Owner[next] != LandFronts.None && !from.ContainsKey(next))
                {
                    from[next] = from[at] + 1;
                    queue.Enqueue(next);
                }
        }
        LandCell middle = land.Map.Cells.Where(c => from.TryGetValue(c.Index, out int h) && h == 3 && !c.Coast && land.Next[c.Index].All(x => !land.Map.Cells[x].Coast) && land.FrontOf(c) == "korea").OrderBy(c => c.Index).First();
        land.SetOwner(middle, Blue);
        DivisionState cut = state.Fronts.Divisions.Where(d => d.SideId == Blue).OrderBy(d => d.Id, StringComparer.Ordinal).First();
        cut.CellId = middle.Id;
        cut.WasSupplied = true;
        cut.Organisation = land.Battle.FullOrganisation(cut);
        cut.MovingTo = null;
        cut.Attacking = null;
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == Red && d.CellId == middle.Id))
            d.CellId = land.Map.Cells[land.Next[middle.Index].First()].Id;
        land.Battle.Prepare();
        state.Now = state.Now.AddHours(1);
        land.Update();
        BreakoutWay way = state.Fronts.Breakouts.Single(b => b.SideId == Blue).Ways[0];
        LandPlanArrow relief = Ours(state, land).Single(a => a.Kind == LandPlanKind.Relief);
        Assert.True(relief.Label == "RELIEF" && relief.Arms.Count == 1 && relief.Title.Contains("relief") && relief.Facts.Single().Value.Contains("km through"), relief.Title);
        Assert.True(Near(relief.Arms[0].From, land.Map.Cell(way.Home).Centre), "from our ground at the way's far end");
        LandCell door = way.Cells.Select(id => land.Map.Cell(id)).First(c => land.Owner[c.Index] != me);
        Assert.True(Near(relief.Arms[0].To, door.Centre), "to the pocket's way out");
    }

    // --- The toggle, the window, the save -------------------------------------------------------------------------------------------------------

    // (Rule5) The toggle off: nothing at all; on by default, last of the INTEL row, the layer reading it.
    public static void TheToggleOffHidesThem()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        Standing(state, Blue).Objective = Aim(land, Red, Blue).Id;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        Assert.True(LandPlans.Arrows(state, land, Blue).Count == 2 && LandPlans.Arrows(state, land, Blue, shown: false).Count == 0, "off: none");
        string ui = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src"));
        string layers = File.ReadAllText(Path.Combine(ui, "UI", "Map", "IntelLayers.cs")), options = File.ReadAllText(Path.Combine(ui, "Game", "Session", "ModOptions.cs"));
        string layer = File.ReadAllText(Path.Combine(ui, "UI", "Map", "LandPlanLayer.cs")), sim = File.ReadAllText(Path.Combine(ui, "Core", "Sim", "CampaignSim.cs"));
        string row = layers.Substring(layers.IndexOf("Make(Action changed)", StringComparison.Ordinal));
        Assert.True(row.LastIndexOf("Toggle(\"", StringComparison.Ordinal) == row.IndexOf("Toggle(\"Land plans\"", StringComparison.Ordinal) && layers.Contains("On by default."), "last of the row");
        Assert.True(options.Contains("public bool ShowLandPlans = true;") && layer.Contains("ModOptions.Current.ShowLandPlans"), "on by default, read by the layer");
        Assert.True(sim.Contains("GradedReports.Fronts = Fronts;"), "the campaign's reports see its land war");
    }

    // (Rule6) In the reports' list as LAND OFFENSIVE, with its place for Show on map, its arrow's age, its naval message.
    public static void TheReportIsListedAsLandOffensive()
    {
        var (state, land, intel) = War();
        LandCell target = Aim(land, Blue, Red);
        Standing(state, Red).Objective = target.Id;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        IntelBoard.ReportLine line = IntelBoard.Reports(state).Single();
        Assert.True(line.Kind == ReportKind.LandOffensive && line.KindName.ToUpperInvariant() == "LAND OFFENSIVE", line.KindName);
        Assert.True(line.HasArea && line.Area is GeoPoint at && Near(at, target.Centre) && line.AreaNm == 0, "Show on map: its place, no circle");
        Assert.True(line.AreaLabel == "arrow · 0 h" && line.ArrowOpacity == 1, line.AreaLabel);
        Assert.True(state.IntelOf(Blue).ReportAreas.Count == 0, "no report area on the map: an arrow");
        IntelBoard.Message message = IntelBoard.MessageOf(state, line);
        Assert.True(message.Subject.Contains("ENEMY") && message.Subject.Contains(line.Place.ToUpperInvariant()) && message.Footer.Contains("unless a new report confirms it")
                    && message.Paragraphs.Last().ToUpperInvariant().Contains("PLOTTED ON THE FRONT MAP"), message.Subject);
        state.Now = state.Now.AddHours(26);
        Assert.True(IntelBoard.Reports(state).Single().AreaLabel == "arrow · 26 h", "its age follows");
        state.Now = state.Now.AddHours(30);
        Assert.True(IntelBoard.Reports(state).Single().AreaLabel == "arrow gone" && IntelBoard.Reports(state).Single().HasArea, "gone from the map, still in the log");
    }

    // (Hard rule) Under the tooltip's words nothing of the truth: a wrong arrow's tip names only the report's place.
    public static void ATooltipSaysOnlyWhatTheReportSaid()
    {
        var (state, land, intel) = War();
        LandCell real = Aim(land, Blue, Red);
        string realName = LandPlans.PlaceOf(state, land, real);
        Standing(state, Red).Objective = real.Id;
        With(1, 1, () => intel.LandPlanWarnings(Blue, Red));
        LandPlanArrow arrow = Theirs(state, land).Single();
        string tip = string.Join(" | ", new[] { arrow.Title, arrow.Words, arrow.Foot }.Concat(arrow.Facts.Where(f => f.Key != "Believed").Select(f => f.Value)));
        Assert.True(!tip.Contains(realName), tip);
    }

    // (Hard rules) The same game tells the same; a save keeps the reports, the arrows and their ages, and an older save loads with none.
    public static void ReportsAndArrowsSurviveALoad()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        With(1, null, () => intel.LandPlanWarnings(Blue, Red));
        state.Now = state.Now.AddHours(5);
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "plans" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, state.Definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        LandFronts again = LandFrontTests.LandOf(loaded);
        string Picture(CampaignState s, LandFronts l) => string.Join(";", LandPlans.Arrows(s, l, Blue).Select(a => $"{a.Grade}/{a.AgeHours}/{a.Opacity}/{a.Doubtful}/{a.Title}/{a.Arms[0].From.Lat:0.0000}/{a.Arms[0].To.Lon:0.0000}/{a.Words}"));
        Assert.True(Theirs(loaded, again).Count == 1 && Theirs(loaded, again).Single().AgeHours == 5 && Picture(state, land) == Picture(loaded, again), Picture(loaded, again));
        Assert.True(string.Join(",", Told(loaded).Select(r => r.Text)) == string.Join(",", Told(state).Select(r => r.Text)), "the reports too");
        // An older save has none of it.
        JObject root;
        using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, MaxDepth = 512 })
            root = JObject.Load(reader);
        foreach (JProperty p in root.Descendants().OfType<JProperty>().Where(p => p.Name == "LandPlans" || p.Name == "LandPlansWeighed").ToList())
            p.Remove();
        foreach (JObject r in root.Descendants().OfType<JObject>().Where(o => (string)o["Kind"] == "LandOffensive").ToList())
            r.Remove();
        CampaignState older = CampaignSave.Read(root.ToString(Formatting.None), state.Definition, out _, out refused);
        Assert.True(older != null && Theirs(older, LandFrontTests.LandOf(older)).Count == 0, $"an older save loads with none ({refused})");
    }

    // (Hard rule) A second game with the same seed tells the same reports at the same hours.
    public static void TheSameGameTellsTheSame()
    {
        string Run()
        {
            var (state, land, intel) = War();
            state.GroupSeed = 77;
            Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
            for (int hour = 0; hour < 96; hour++)
            {
                intel.LandPlanWarnings(Blue, Red);
                state.Now = state.Now.AddHours(1);
            }
            return string.Join("|", Told(state).Select(r => $"{r.At:o}/{r.Grade}/{r.Text}"));
        }
        string one = Run();
        Assert.True(one.Length > 0 && one == Run(), one);
    }

    // The schedule through the reports' hour, under the fog, reaches it; with the fog off, none.
    public static void TheHourlyLookTellsOfThem()
    {
        var (state, land, intel) = War();
        Assert.True(state.Definition.fogOfWar, "the campaign's fog");
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        With(1, 0, () => intel.Update());
        Assert.True(Told(state).Count == 1 && Theirs(state, land).Count == 1, $"{Told(state).Count} told");
    }

    // A breakout as the game makes it, with a home and a way's cells: nothing told, nothing drawn.
    public static void ARealBreakoutIsNeitherToldNorDrawn()
    {
        var (state, land, intel) = War();
        LandCell home = Korea(land, Red).Where(c => land.Contact[c.Index]).OrderBy(c => c.Index).First();
        LandCell door = land.Map.Cells[land.Next[home.Index].First(n => land.Owner[n] == Index(land, Blue))];
        var way = new BreakoutWay { Home = home.Id };
        way.Cells.Add(door.Id);
        var breakout = new Breakout { SideId = Red };
        breakout.Ways.Add(way);
        state.Fronts.Breakouts.Add(breakout);
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        Assert.True(Told(state).Count == 0 && Theirs(state, land).Count == 0, $"{Told(state).Count} told, {Theirs(state, land).Count} drawn");
    }

    // The whole sentence, the row's flag and the naval message say nothing of whether a report is wrong.
    public static void NothingInTheWholeReportTellsAWrongOne()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        var right = new HashSet<string>();
        var wrong = new HashSet<string>();
        With(1, 0.5, () =>
        {
            for (int seed = 1; seed <= 800; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                intel.LandPlanWarnings(Blue, Red);
                IntelReport r = Told(state).SingleOrDefault();
                if (r == null)
                    continue;
                IntelBoard.ReportLine line = IntelBoard.Reports(state).Single();
                IntelBoard.Message message = IntelBoard.MessageOf(state, line);
                Assert.True(line.Unverified == IntelBoard.Unverified(r.Reliability, r.Credibility), $"the row's flag is the grade's alone: {r.Grade}");
                string text = System.Text.RegularExpressions.Regex.Replace(r.Text.Replace(r.Place, "X"), "expected [^.]*\\.", "expected T.");
                (r.Wrong ? wrong : right).Add($"{line.Unverified}|{text}|{message.Subject.Replace(r.Place.ToUpperInvariant(), "X")}");
            }
        });
        Assert.True(right.SetEquals(wrong), $"only right: {string.Join(" ; ", right.Except(wrong))} || only wrong: {string.Join(" ; ", wrong.Except(right))}");
    }

    // A reload the same day does not weigh the plan again: the same game tells the same.
    public static void AReloadDoesNotWeighAPlanTwiceInADay()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        Assert.True(Told(state).Count == 1, "told once");
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "plans" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(state, header), state.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        LandFronts again = LandFrontTests.LandOf(loaded);
        again.Update();
        var after = new IntelReports(loaded, new FixedCatalog(), null) { Fronts = again };
        With(1, 0, () => after.LandPlanWarnings(Blue, Red));
        Assert.True(Told(loaded).Count == 1, $"{Told(loaded).Count} told after the reload");
    }

    // (Core tests cannot run the layer) The wiring the map really takes, read from its source: its switch, what off hides, the doubtful dash, Show on map, the lines put right when shown again.
    public static void TheToggleAndTheDashReachTheMap()
    {
        string src = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src"));
        string Source(params string[] path) => File.ReadAllText(Path.Combine(new[] { src }.Concat(path).ToArray()));
        string layers = Source("UI", "Map", "IntelLayers.cs"), layer = Source("UI", "Map", "LandPlanLayer.cs"), ui = Source("UI", "CampaignUI.cs");
        string rows = Source("UI", "Intel", "IntelRows.cs"), reports = Source("UI", "Intel", "IntelWindowViewModel.Reports.cs");
        Assert.True(layers.Contains("() => ModOptions.Current.ShowLandPlans, v => ModOptions.Current.ShowLandPlans = v"), "the flyout's switch reads and writes its own option");
        Assert.True(layer.Contains("bool shown = !hidden && ModOptions.Current.ShowLandPlans;"), "the layer's switch");
        Assert.True(layer.Contains("Lines.Visibility = Chips.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;"), "off hides what is drawn");
        Assert.True(layer.Contains("slot.Shaft.Ink.StrokeDashArray = arrow.Doubtful ?"), "a doubtful shaft is dashed");
        // ((Globe map, package 5) Shown again, its globe group told once (the flat map's prods, which placed its baked lines for
        // the present view, went with it).)
        Assert.True(layer.Contains("GlobeLines.Restyle(GlobeLines.Plans);") && !layer.Contains("Prod()"), "shown again: its globe group told");
        Assert.True(layer.Contains("public void Pick(string key)") && reports.Contains("PickArrow?.Invoke(key);") && ui.Contains("_strategy.Intel.PickArrow = PickLandPlan;") && ui.Contains("options.ShowLandPlans = true;"),
                    "Show on map lights its arrow, Land plans turned on for it");
        // (The chain's every link: the row's and the message's Show, the campaign's handing it on, the layer lighting it.)
        Assert.True(reports.Contains("Light(row.LandPlan, row.PlotKey);") && reports.Contains("Light(line.Kind == ReportKind.LandOffensive, line.PlotKey);"), "both Show on map buttons ask for it");
        Assert.True(ui.Contains("_frontLayer.PickPlan(key);") && Source("UI", "Map", "FrontLayer.cs").Contains("_plans?.Pick(key)"), "handed on to the layer");
        Assert.True(layer.Contains("Glow(_arrows.Find(a => a.Key == _pick));"), "lit");
        Assert.True(Source("UI", "Map", "FrontLayer.cs").Contains("_plans?.TipShown == true") && layer.Contains("public bool TipShown"), "the front line's tip gives way to an arrow's");
        Assert.True(rows.Contains("At.HasValue && (!LandPlan || _arrowOpacity > 0)"), "no Show on map for an arrow gone");
        Assert.True(layer.Contains("state.IntelOf(player).Contacts"), "only what the player sees takes a click from an arrow");
    }

    // A plan is weighed at its front's seeded hour of the day, not all on the day's first tick; once a day still.
    public static void APlanIsWeighedAtItsFrontsSeededHour()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        DateTime start = state.Now;
        var hours = new HashSet<int>();
        With(1, 0, () =>
        {
            IntelReports.LandPlanAtOnce = false;
            for (int seed = 1; seed <= 120; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                state.Now = start;
                for (int hour = 0; hour < 24; hour++)
                {
                    intel.LandPlanWarnings(Blue, Red);
                    state.Now = state.Now.AddHours(1);
                }
                Assert.True(Told(state).Count == 1, $"once in the day: {Told(state).Count}");
                hours.Add((int)(Told(state)[0].At - start).TotalHours);
            }
        });
        Console.WriteLine($"    {hours.Count} different hours of the day");
        Assert.True(hours.Count >= 18, $"{hours.Count} hours");
    }

    // A wrong place is kept for some days, as a deception would be: the next wrong report confirms it, a later period's may name another.
    public static void ADeceptionRepeatsForSomeDays()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        DateTime start = state.Now;
        int keep = (int)IntelReports.GuessKeepDays, pairs = 0;
        var places = new HashSet<string>();
        With(1, 1, () =>
        {
            for (int seed = 1; seed <= 25; seed++)
                for (int period = 0; period < 3; period++)
                    foreach (var (first, second) in new[] { (0, 1), (1, 2) })
                    {
                        state.GroupSeed = seed;
                        Forget(state);
                        state.Now = start.AddDays(period * keep + first);
                        intel.LandPlanWarnings(Blue, Red);
                        state.Now = start.AddDays(period * keep + second);
                        intel.LandPlanWarnings(Blue, Red);
                        if (Told(state).Count < 2)
                            continue;
                        pairs++;
                        Assert.True(Book(state).LandPlans.Count == 1 && Told(state)[0].Place == Told(state)[1].Place, $"seed {seed}: {string.Join(" / ", Told(state).Select(r => r.Text))}");
                        LandPlanMark mark = Book(state).LandPlans.Single();
                        Assert.True(mark.Confirmed > mark.First, "confirmed as a right one would be");
                        places.Add(Told(state)[0].Place);
                    }
            state.GroupSeed = 1;
            Forget(state);
            for (int period = 0; period <= 12; period++)
            {
                state.Now = start.AddDays(period * keep);
                intel.LandPlanWarnings(Blue, Red);
            }
        });
        Console.WriteLine($"    {pairs} pairs of wrong reports, {places.Count} places named");
        Assert.True(pairs > 100, $"{pairs} pairs");
        Assert.True(Told(state).Select(r => r.Place).Distinct().Count() > 1, "and not for ever");
    }

    // A real objective always has a value, so a wrong one has too: a plain cell would give it away; with none to name, no report.
    public static void AWrongObjectiveIsAlwaysAPlaceWorthHaving()
    {
        var (state, land, intel) = War();
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        LandFronts.FrontKey key = land.Key("korea");
        var reach = new HashSet<int>(land.Battle.ObjectiveReach(key, Index(land, Red), LandPlans.LineCells(land, key, Index(land, Red)), land.Battle.OwnGroundOnly(key, Red)).Select(r => r.Cell));
        int drawn = 0;
        With(1, 1, () =>
        {
            for (int seed = 1; seed <= 200; seed++)
            {
                state.GroupSeed = seed;
                Forget(state);
                intel.LandPlanWarnings(Blue, Red);
                foreach (LandPlanArrow arrow in Theirs(state, land))
                {
                    drawn++;
                    LandCell named = land.Map.Cell(arrow.Key.Substring(arrow.Key.LastIndexOf('/') + 1));
                    Assert.True(land.Battle.ValueFromState(named.Index) > 0, arrow.Title);
                    Assert.True(reach.Contains(named.Index), $"{arrow.Title}: within what the front can reach");
                }
            }
        });
        Console.WriteLine($"    {drawn} wrong objectives of 200");
        Assert.True(drawn > 100, $"{drawn}");
    }

    // A wrong report that names a place a right report already drew confirms that arrow: one mark, not two arrows on one place.
    public static void AWrongReportOnARightReportsPlaceConfirmsIt()
    {
        var (state, land, intel) = War();
        LandCell real = Aim(land, Blue, Red);
        DateTime start = state.Now;
        int checkedSeeds = 0;
        With(1, 1, () =>
        {
            for (int seed = 1; seed <= 30; seed++)
            {
                // (Where the wrong report would go, the real plan being `real`.)
                state.GroupSeed = seed;
                Forget(state);
                state.Now = start.AddDays(1);
                Standing(state, Red).Objective = real.Id;
                intel.LandPlanWarnings(Blue, Red);
                if (Book(state).LandPlans.Count == 0)
                    continue;
                string named = Book(state).LandPlans.Single().Key;
                LandCell place = land.Map.Cell(named.Substring(named.LastIndexOf('/') + 1));
                // (A right report draws it first, of a plan on that very place.)
                Forget(state);
                state.Now = start;
                Standing(state, Red).Objective = place.Id;
                odds(0);
                intel.LandPlanWarnings(Blue, Red);
                Assert.True(Book(state).LandPlans.Single().Key == named, "the right report's arrow");
                // (The plan moves on; the wrong report of it the next day names the same place.)
                state.Now = start.AddDays(1);
                Standing(state, Red).Objective = real.Id;
                odds(1);
                intel.LandPlanWarnings(Blue, Red);
                LandPlanMark mark = Book(state).LandPlans.Single();
                Assert.True(mark.Key == named && mark.First == start && mark.Confirmed == state.Now && Told(state).Count == 2, $"{Book(state).LandPlans.Count} marks, {Told(state).Count} reports");
                checkedSeeds++;
            }
        });
        Assert.True(checkedSeeds > 20, $"{checkedSeeds} seeds");

        static void odds(double wrong)
        {
            for (int i = 0; i < IntelReports.WrongByBand.Length; i++)
                IntelReports.WrongByBand[i] = wrong;
        }
    }

    // A finger of blue's into the North, `fraction` of the way along the line from the west: somewhere for a wrong pincer's neck.
    private static HashSet<int> CarveFinger(CampaignState state, LandFronts land, double fraction, int length, int halfWidth)
    {
        byte red = Index(land, Red), blue = Index(land, Blue);
        bool Theirs(int c) => land.FrontOf(land.Map.Cells[c]) == "korea" && land.Owner[c] == red;
        int CoastNear(int c) => (land.Map.Cells[c].Coast ? 1 : 0) + land.Next[c].Count(x => land.Map.Cells[x].Coast);
        List<LandCell> line = land.Map.Cells.Where(c => Theirs(c.Index) && land.Next[c.Index].Any(x => land.Owner[x] == blue)).OrderBy(c => c.Centre.Lon).ThenBy(c => c.Index).ToList();
        LandCell start = line[(int)(fraction * (line.Count - 1))];
        var path = new List<int> { start.Index };
        while (path.Count < length && land.Next[path[path.Count - 1]].Any(x => Theirs(x) && !path.Contains(x)))
            path.Add(land.Next[path[path.Count - 1]].Where(x => Theirs(x) && !path.Contains(x)).OrderBy(CoastNear).ThenByDescending(x => land.Map.Cells[x].Centre.Lat).ThenBy(x => x).First());
        var finger = new HashSet<int>(path);
        for (int hop = 0; hop < halfWidth; hop++)
            foreach (int c in finger.ToList())
                foreach (int n in land.Next[c])
                    if (Theirs(n))
                        finger.Add(n);
        foreach (int c in finger)
            land.SetOwner(land.Map.Cells[c], Blue);
        var ids = new HashSet<string>(finger.Select(c => land.Map.Cells[c].Id));
        LandCell refuge = land.Map.Cells.First(c => Theirs(c.Index) && !land.Next[c.Index].Any(finger.Contains));
        foreach (DivisionState d in state.Fronts.Divisions.Where(d => d.SideId == Red && ids.Contains(d.CellId)))
            d.CellId = refuge.Id;
        return finger;
    }

    // How far round along `me`'s line it is between the cells at two points, over the way straight across; infinite if the line doesn't join them.
    private static double WayRound(LandFronts land, byte me, GeoPoint from, GeoPoint to)
    {
        int a = land.Map.NearestCell(from.Lat, from.Lon, 15).Index, b = land.Map.NearestCell(to.Lat, to.Lon, 15).Index;
        var best = new Dictionary<int, double> { [a] = 0 };
        var open = new SortedSet<(double Way, int Cell)> { (0, a) };
        while (open.Count > 0)
        {
            (double way, int at) = open.Min;
            open.Remove(open.Min);
            foreach (int n in land.Next[at])
                if (land.Owner[n] == me && land.Contact[n])
                {
                    double further = way + GeoPoint.DistanceNm(land.Map.Cells[at].Centre, land.Map.Cells[n].Centre);
                    if (!best.TryGetValue(n, out double had) || further < had - 1e-9)
                    {
                        open.Remove((had, n));
                        best[n] = further;
                        open.Add((further, n));
                    }
                }
        }
        return best.TryGetValue(b, out double found) ? found / Math.Max(1, GeoPoint.DistanceNm(from, to)) : double.PositiveInfinity;
    }

    private sealed class PincerShapes
    {
        public readonly List<(bool City, double Angle, double Longest)> Right = new List<(bool, double, double)>(), Wrong = new List<(bool, double, double)>();
        public readonly List<double> WrongWayRound = new List<double>();
        public int Objectives;
    }

    private static (bool, double, double) Shape(LandFronts land, GeoPoint neck, List<LandPlanArm> arms)
    {
        LandCell cell = land.Map.NearestCell(neck.Lat, neck.Lon, 15);
        return (cell.Cities.Length > 0 || cell.BaseIds.Length > 0, LandPlans.AngleBetween(arms), arms.Max(a => GeoPoint.DistanceNm(a.From, a.To)));
    }

    // The front AI's own pincers on real fingers (right); wrong reports over many seeds on Korea with two fingers of ours, the real pincer on the first, so that the second is where the line wraps our ground elsewhere.
    private static PincerShapes PincersOnFingers()
    {
        var shapes = new PincerShapes();
        var configs = new[] { (6, 0), (8, 0), (6, 1), (8, 1), (10, 1), (6, 2), (8, 2) };
        foreach (var (length, width) in configs)
        {
            var (state, land, _) = FrontAiTests.KoreaWithAFinger(length: length, halfWidth: width);
            FrontAiTests.Step(state, land);
            List<string> pincer = Standing(state, Red).Pincer;
            if (pincer != null && LandPlans.PincerArms(land, pincer, Index(land, Red), out LandCell realNeck) is List<LandPlanArm> arms)
                shapes.Right.Add(Shape(land, realNeck.Centre, arms));
        }
        foreach (var (length, width) in configs)
        {
            var (state, land, intel) = War(oldLine: true);
            HashSet<int> first = CarveFinger(state, land, 0.3, length, width);
            CarveFinger(state, land, 0.7, length, width);
            byte me = Index(land, Red);
            LandFronts.FrontKey key = land.Key("korea");
            List<string> real = null;
            foreach (List<int> stretch in FrontSectors.Stretches(LandPlans.LineCells(land, key, me), i => land.Next[i]))
                foreach (var (a, b) in land.Battle.Bulges(stretch, me, IntelReports.LandWrongBulgeCells, IntelReports.LandWrongBulgeRatio, IntelReports.LandWrongNeckNm))
                    if (LandPlans.AcrossNeck(land, key, me, stretch[a], stretch[b]) is List<string> corridor && corridor.Any(id => first.Contains(land.Map.Cell(id).Index)))
                        real = corridor;
            if (real == null)
                continue;
            Standing(state, Red).Pincer = real;
            With(1, 1, () =>
            {
                for (int seed = 1; seed <= 60; seed++)
                {
                    state.GroupSeed = seed;
                    Forget(state);
                    intel.LandPlanWarnings(Blue, Red);
                    foreach (LandPlanMark mark in Book(state).LandPlans)
                    {
                        if (mark.Kind != LandPlanKind.Pincer)
                        {
                            shapes.Objectives++;
                            continue;
                        }
                        shapes.Wrong.Add(Shape(land, mark.Target, mark.Arms));
                        shapes.WrongWayRound.Add(WayRound(land, me, mark.Arms[0].From, mark.Arms[1].From));
                    }
                }
            });
        }
        return shapes;
    }

    // A wrong pincer's neck has his line wrapped round it: from one arm's start to the other along his line is well over the way straight across, as at a real bulge.
    public static void AWrongPincersNeckHasTheLineWrappedRoundIt()
    {
        PincerShapes shapes = PincersOnFingers();
        Console.WriteLine($"    {shapes.Wrong.Count} wrong pincers, {shapes.Objectives} turned objectives; way round p10 {shapes.WrongWayRound.OrderBy(w => w).ElementAt(shapes.WrongWayRound.Count / 10):0.00}, p50 {shapes.WrongWayRound.OrderBy(w => w).ElementAt(shapes.WrongWayRound.Count / 2):0.00}");
        Assert.True(shapes.Wrong.Count > 100, $"{shapes.Wrong.Count} wrong pincers");
        Assert.True(shapes.WrongWayRound.All(w => w >= IntelReports.LandWrongBulgeRatio - 0.3 && !double.IsInfinity(w)), string.Join(" ", shapes.WrongWayRound.Where(w => w < 1.1 || double.IsInfinity(w)).Take(10)));
    }

    // A wrong pincer looks like a right one: no likelier on a city or base, its arms about as head-on and as long. The right ones are the front AI's own, cut across real fingers.
    public static void AWrongPincerLooksLikeARightOne()
    {
        PincerShapes shapes = PincersOnFingers();
        List<(bool City, double Angle, double Longest)> right = shapes.Right, wrong = shapes.Wrong;
        double Share(List<(bool City, double Angle, double Longest)> set) => (double)set.Count(s => s.City) / set.Count;
        double Percentile(IEnumerable<double> values, double p)
        {
            List<double> sorted = values.OrderBy(v => v).ToList();
            return sorted[Math.Min(sorted.Count - 1, (int)(p * sorted.Count))];
        }
        Console.WriteLine($"    right {right.Count}: on a city {Share(right):P0}, angle {right.Min(s => s.Angle):0}-{right.Max(s => s.Angle):0}, longest arm {right.Min(s => s.Longest):0}-{right.Max(s => s.Longest):0} nm");
        Console.WriteLine($"    wrong {wrong.Count}: on a city {Share(wrong):P0}, angle p10 {Percentile(wrong.Select(s => s.Angle), 0.1):0} p50 {Percentile(wrong.Select(s => s.Angle), 0.5):0}, longest arm p50 {Percentile(wrong.Select(s => s.Longest), 0.5):0} p90 {Percentile(wrong.Select(s => s.Longest), 0.9):0} nm");
        Assert.True(right.Count >= 4 && wrong.Count > 100, $"{right.Count} right, {wrong.Count} wrong");
        Assert.True(Share(wrong) <= Share(right) + 0.05, $"on a city: wrong {Share(wrong):P0}, right {Share(right):P0}");
        Assert.True(Math.Abs(wrong.Average(s => s.Angle) - right.Average(s => s.Angle)) <= 35, $"mean angle: wrong {wrong.Average(s => s.Angle):0}, right {right.Average(s => s.Angle):0}");
        Assert.True(wrong.Max(s => s.Longest) <= Math.Max(70, right.Max(s => s.Longest) + 15), $"longest arm {wrong.Max(s => s.Longest):0} nm");
    }

    // A wrong objective lies as deep as a right one, as a real plan is chosen: Korea's real objectives through three weeks of war, wrong ones at each over many seeds.
    public static void AWrongObjectiveIsAsDeepAsARightOne()
    {
        var (state, land, intel) = War();
        var right = new List<double>();
        var wrong = new List<double>();
        byte red = Index(land, Red);
        for (int hour = 0; hour < 21 * 24; hour++)
        {
            FrontAiTests.Step(state, land);
            FrontSideState standing = Standing(state, Red);
            if (state.Now.Hour % LandBattle.TransferHours != 1 || standing.Pincer != null || land.Map.Cell(standing.Objective) is not LandCell real || land.Owner[real.Index] == red)
                continue;
            right.Add(LandPlans.ObjectiveArms(land, LandPlans.LineCells(land, land.Key("korea"), red), real)[0] is LandPlanArm arm ? GeoPoint.DistanceNm(arm.From, arm.To) : 0);
            With(1, 1, () =>
            {
                for (int seed = 1; seed <= 12; seed++)
                {
                    state.GroupSeed = seed;
                    Forget(state);
                    intel.LandPlanWarnings(Blue, Red);
                    foreach (LandPlanMark mark in Book(state).LandPlans)
                        wrong.Add(GeoPoint.DistanceNm(mark.Arms[0].From, mark.Arms[0].To));
                }
            });
            Forget(state);
        }
        double Percentile(List<double> set, double p) => set.OrderBy(v => v).ElementAt(Math.Min(set.Count - 1, (int)(p * set.Count)));
        Console.WriteLine($"    right {right.Count}: p50 {Percentile(right, 0.5):0} max {right.Max():0} nm; wrong {wrong.Count}: p50 {Percentile(wrong, 0.5):0} p90 {Percentile(wrong, 0.9):0} nm");
        Assert.True(right.Count >= 8 && wrong.Count > 60, $"{right.Count} right, {wrong.Count} wrong");
        Assert.True(Percentile(wrong, 0.5) <= Percentile(right, 0.5) + 12, "as near as a real one, by the median");
        Assert.True(Percentile(wrong, 0.9) <= right.Max() + 20, "and not far past the deepest real one");
    }

    // A counter-attacking enemy's wrong objectives, like its real ones, are on ground it started with.
    public static void ACounterAttackingEnemysWrongPlaceIsItsOwnLostGround()
    {
        var (state, land, _) = War();
        byte blue = Index(land, Blue), red = Index(land, Red);
        // (Red has driven in four cells deep: blue's lost ground, and red's own behind it within a front's reach, which a wrong place must not take.)
        for (int ring = 0; ring < 4; ring++)
            foreach (LandCell cell in Korea(land, Blue).Where(c => land.Next[c.Index].Any(n => land.Owner[n] == red)).ToList())
                land.SetOwner(cell, Red);
        land.Battle.Prepare();
        var intel = new IntelReports(state, new FixedCatalog(), null) { Fronts = land };
        Assert.True(land.Battle.OwnGroundOnly(land.Key("korea"), Blue) && !land.Battle.OwnGroundOnly(land.Key("korea"), Red), "blue only counter-attacks there");
        FrontSideState standing = state.Fronts.Front("korea").SideOf(Blue);
        standing.Objective = Korea(land, Red).Where(c => land.Contact[c.Index] && land.StartOwner[c.Index] == blue).OrderBy(c => c.Index).First().Id;
        int drawn = 0;
        With(1, 1, () =>
        {
            for (int seed = 1; seed <= 120; seed++)
            {
                state.GroupSeed = seed;
                state.IntelReports = new ReportBook();
                intel.LandPlanWarnings(Red, Blue);
                foreach (LandPlanMark mark in state.IntelReports.Of(Red).LandPlans)
                {
                    drawn++;
                    LandCell aim = land.Map.NearestCell(mark.Target.Lat, mark.Target.Lon, 15);
                    Assert.True(land.StartOwner[aim.Index] == blue, $"{mark.Place} was always red's");
                }
            }
        });
        Console.WriteLine($"    {drawn} wrong places of 120, all on blue's own lost ground");
        Assert.True(drawn > 60, $"{drawn}");
    }

    // The same rule for a corridor: across ground the side never held, there is none for it when it may only retake its own.
    public static void ACounterAttackingEnemysCorridorIsOnItsOwnLostGround()
    {
        var (_, land, _) = War();
        byte blue = Index(land, Blue);
        LandFronts.FrontKey key = land.Key("korea");
        int found = 0;
        foreach (int from in LandPlans.LineCells(land, key, blue))
            foreach (int to in LandPlans.LineCells(land, key, blue))
                if (from != to && LandPlans.AcrossNeck(land, key, blue, from, to) is List<string> corridor && corridor.All(id => land.StartOwner[land.Map.Cell(id).Index] != blue))
                {
                    found++;
                    Assert.True(LandPlans.AcrossNeck(land, key, blue, from, to, ownGroundOnly: true) == null, $"{land.Map.Cells[from].Id} to {land.Map.Cells[to].Id} over ground never blue's");
                }
        Assert.True(found > 0, "corridors over red's own ground exist to be refused");
    }

    // A wrong pincer's corridor across a real bulge: as a real one's, over the bulge's ground, within the corridor's limit, joining two ends of the stretch.
    public static void TheNeckOfARealBulgeIsFound()
    {
        var (state, land, finger) = FrontAiTests.KoreaWithAFinger(length: 8, halfWidth: 1);
        FrontAiTests.Step(state, land);
        byte red = Index(land, Red);
        LandFronts.FrontKey key = land.Key("korea");
        var line = LandPlans.LineCells(land, key, red);
        var necks = new List<List<string>>();
        foreach (List<int> stretch in FrontSectors.Stretches(line, i => land.Next[i]))
            foreach (var (a, b) in land.Battle.Bulges(stretch, red))
                if (LandPlans.AcrossNeck(land, key, red, stretch[a], stretch[b]) is List<string> corridor)
                    necks.Add(corridor);
        Assert.True(necks.Count > 0, "a neck across the finger");
        foreach (List<string> corridor in necks)
            Assert.True(corridor.Count <= LandBattle.PincerMaxCorridor && corridor.All(id => land.Owner[land.Map.Cell(id).Index] == Index(land, Blue)), string.Join(" ", corridor));
        Assert.True(necks.Any(c => c.Any(id => finger.Contains(land.Map.Cell(id).Index))), "over the bulge's ground");
    }

    // A pincer's chip at its neck; an arrow or a corridor going east or west has its chip under it, one going north or south beside it.
    public static void TheChipStaysClearOfTheArms()
    {
        var (state, land, intel) = War();
        Standing(state, Blue).Pincer = Corridor(land, Red, Blue);
        LandPlanArrow pincer = Ours(state, land).Single();
        double acrossEast = Math.Abs(GeoPoint.Lon180(pincer.Arms[0].To.Lon - pincer.Arms[0].From.Lon)), acrossNorth = Math.Abs(pincer.Arms[0].To.Lat - pincer.Arms[0].From.Lat);
        Assert.True(pincer.ChipBelow == acrossEast > acrossNorth && Near(pincer.LabelAt, pincer.Target), "at the neck, clear of the arms");
        Standing(state, Red).Objective = Aim(land, Blue, Red).Id;
        With(1, 0, () => intel.LandPlanWarnings(Blue, Red));
        LandPlanArrow arrow = Theirs(state, land).Single();
        double east = Math.Abs(GeoPoint.Lon180(arrow.Arms[0].To.Lon - arrow.Arms[0].From.Lon)), north = Math.Abs(arrow.Arms[0].To.Lat - arrow.Arms[0].From.Lat);
        Assert.True(arrow.ChipBelow == east > north, $"{east:0.00} east, {north:0.00} north");
    }

    // --- The drawing's sums ------------------------------------------------------------------------------------------------------------------

    // The head and tick in fixed pixels at any zoom and latitude; a short arrow's smaller.
    public static void TheHeadIsInFixedPixels()
    {
        double Px(GeoPoint a, GeoPoint b, double ppd) => Math.Sqrt(Math.Pow(GeoPoint.Lon180(a.Lon - b.Lon), 2) + Math.Pow(a.Lat - b.Lat, 2)) * ppd;
        foreach (double lat in new[] { 37.0, 68.0 })
            foreach (double ppd in new[] { 90.0, 362.0 })
            {
                List<GeoPoint> shaft = LandPlans.Shaft(new GeoPoint(lat, 127), new GeoPoint(lat + 1.2, 127.1), 0);
                LandPlans.HeadShape head = LandPlans.Head(shaft, false, ppd);
                Assert.True(Math.Abs(Px(head.First[0], head.First[1], ppd) - LandPlans.WingPx) < 0.01 && Math.Abs(Px(head.First[2], head.First[1], ppd) - LandPlans.WingPx) < 0.01, $"the wings at {lat}, {ppd}");
                Assert.True(Math.Abs(Px(head.Second[1], head.First[1], ppd) - LandPlans.SecondBackPx) < 0.01 && Math.Abs(Px(head.Second[0], head.Second[1], ppd) - LandPlans.WingPx * LandPlans.SecondShare) < 0.01, "the second chevron");
                Assert.True(Math.Abs(Px(head.Tick[0], head.Tick[1], ppd) - 2 * LandPlans.TickPx) < 0.01 && Near(GeoPoint.Midpoint(head.Tick[0], head.Tick[1]), shaft[0]), "the tick");
                LandPlans.HeadShape doubtful = LandPlans.Head(shaft, true, ppd);
                Assert.True(doubtful.Second == null && doubtful.Tick == null && Math.Abs(Px(doubtful.First[0], doubtful.First[1], ppd) - LandPlans.DoubtfulWingPx) < 0.01, "a doubtful head");
            }
        List<GeoPoint> small = LandPlans.Shaft(new GeoPoint(37, 127), new GeoPoint(37.2, 127), 0);
        LandPlans.HeadShape far = LandPlans.Head(small, false, 45);
        Assert.True(Px(far.First[0], far.First[1], 45) < 0.45 * Px(small[0], small[small.Count - 1], 45), "no more than a share of the arrow");
    }

    public static void TheShaftEndsWhereItShouldAndTheMouseFindsIt()
    {
        var from = new GeoPoint(37, 127);
        var to = new GeoPoint(37.6, 127.9);
        List<GeoPoint> shaft = LandPlans.Shaft(from, to, LandPlans.BendShare);
        Assert.True(Near(shaft[0], from) && Near(shaft[shaft.Count - 1], to) && shaft.Count == LandPlans.ShaftPoints + 1, "ends on its ends");
        double straight = GeoPoint.DistanceNm(from, to);
        GeoPoint middle = GeoPoint.Midpoint(from, to);
        Assert.True(Math.Abs(GeoPoint.DistanceNm(shaft[LandPlans.ShaftPoints / 2], middle) - straight * LandPlans.BendShare) < 1, "bulges by its share");
        var arrow = new LandPlanArrow();
        arrow.Arms.Add(new LandPlanArrow.Arm { From = from, To = to, Bend = LandPlans.BendShare, Shaft = shaft });
        var arrows = new List<LandPlanArrow> { arrow };
        Assert.True(LandPlans.Under(arrows, shaft[5], 1) == arrow, "on it");
        Assert.True(LandPlans.Under(arrows, new GeoPoint(35, 125), 1) == null, "far off");
    }
}
