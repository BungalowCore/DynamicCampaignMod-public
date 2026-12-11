using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework O5) Graded reports and enemy commander dossiers: the NATO grade setting how often a report is wrong (A1-B2
// almost always right, C3 about one in four, D4-F6 often), about 2-4 reports a day per side and more while the enemy moves, an area report's
// datum sized by its grade and fading out over 12 h, an intentions report pointing at the side AI's real objective when right, the enemy's
// named commanders per post with national names and replaced on loss or capture, the dossiers learnt by battle, report and capture, the AI
// side's reports stored and unused, an older save loading, and the schedule's cost.
internal static class IntelReportTests
{
    private static CampaignDefinition _pacific;
    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The frozen campaign with East Asia's fleets and sectors, under the fog; the red AI's planning held (nothing moves by itself but what the
    // test moves); `traits`: commanders drawn with traits.
    private static CampaignSim World(bool traits = false, int seed = 0)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        }, commanderTraits: traits);
        if (seed != 0)
        {
            // (Another game: its own draws, the posts drawn again from its seed.)
            sim.State.GroupSeed = seed;
            sim.State.EnemyCommand = new EnemyCommand();
            EnemyCommanders.Sync(sim.State, sim.Catalog);
        }
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        return sim;
    }

    // A red group put out to sea in open water east of Japan, sailed `hoursAgo` from Vladivostok.
    private static TaskForce AtSea(CampaignSim sim, int index = 0, double hoursAgo = 30)
    {
        List<TaskForce> red = sim.State.TaskForces.Where(t => t.SideId == "red" && t.Convoy == null && t.Ships.Count >= 2).ToList();
        TaskForce group = red[index % red.Count];
        group.PortId = null;
        group.Route.Clear();
        group.Position = GeoPoint.Offset(new GeoPoint(35.0, 140.0 + index), 90, 60);
        group.SailedFrom = "vladivostok";
        group.SailedAt = sim.State.Now.AddHours(-hoursAgo);
        return group;
    }

    private static void Quiet(CampaignSim sim)
    {
        foreach (TaskForce t in sim.State.TaskForces)
        {
            t.SailedAt = default;
            t.InPortSince = default;
        }
    }

    // --- Grades -------------------------------------------------------------------------------------------------------------------------------

    // (A1-B2 almost always right, C3 about one in four wrong, D4-F6 often wrong or vague) Over thousands of seeded reports: the
    // grade's band sets the wrong share; the draw gives every grade, A-B about a quarter; a high grade is a notice, the rest routine.
    public static void TheGradeSetsHowOftenAReportIsWrong()
    {
        CampaignSim sim = World();
        AtSea(sim, 0);
        AtSea(sim, 1, 3);
        var byBand = new int[6];
        var wrongByBand = new int[6];
        var vagueByBand = new int[6];
        int notices = 0, highGrades = 0;
        for (int i = 0; i < 6000; i++)
        {
            IntelReport report = sim.GradedReports.Make("blue", "red", new Random(i), "SIGINT");
            if (report == null)
                continue;
            byBand[report.Band]++;
            if (report.Wrong)
                wrongByBand[report.Band]++;
            // (A submarine report is vague at every grade: R3.)
            if (report.Vague && !report.Submarine)
                vagueByBand[report.Band]++;
            bool high = report.Reliability <= 1 && report.Credibility <= 2;
            highGrades += high ? 1 : 0;
            notices += report.Notice ? 1 : 0;
            Assert.True(report.Notice == high, $"a notice only for A-B 1-2 ({report.Grade})");
        }
        foreach (IntelReport sample in sim.State.IntelReports.Of("blue").Reports.GroupBy(r => (r.Kind, r.Wrong)).Select(g => g.First()))
            Console.WriteLine($"    {sample.Grade} {sample.Kind}{(sample.Wrong ? " (wrong)" : "")}: {sample.Text}");
        double Share(int band) => byBand[band] == 0 ? 0 : wrongByBand[band] / (double)byBand[band];
        double low = (wrongByBand[0] + wrongByBand[1]) / (double)Math.Max(1, byBand[0] + byBand[1]);
        double high3 = (wrongByBand[3] + wrongByBand[4] + wrongByBand[5]) / (double)Math.Max(1, byBand[3] + byBand[4] + byBand[5]);
        Console.WriteLine($"    bands {string.Join(", ", byBand)}; wrong {string.Join(", ", Enumerable.Range(0, 6).Select(b => $"{Share(b):P0}"))}; vague {string.Join(", ", vagueByBand)}");
        // (A dossier report's rare high-grade miss tells the truth instead: a little under the table's rate.)
        Assert.True(low < 0.07, $"A1-B2 almost always right ({low:P1} wrong)");
        Assert.True(Share(2) > 0.17 && Share(2) < 0.33, $"C3 about one in four wrong ({Share(2):P1})");
        Assert.True(high3 > 0.38, $"D4-F6 often wrong ({high3:P1})");
        Assert.True(vagueByBand[3] + vagueByBand[4] + vagueByBand[5] > 0 && vagueByBand[0] + vagueByBand[1] + vagueByBand[2] == 0, "vague only from band 3");
        Assert.True(byBand.All(n => n > 0), "every band drawn");
        double ab = Enumerable.Range(0, 4000).Select(i => IntelReports.DrawGrade(new Random(100000 + i))).Count(g => g.Reliability <= 1) / 4000.0;
        Assert.True(ab > 0.19 && ab < 0.29, $"A-B about a quarter of sources ({ab:P1})");
        Assert.True(notices == highGrades && notices > 0, "the high grades told as notices");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Level == MessageLevel.Notice && m.Text.StartsWith("Intelligence report A"))
                    && sim.State.Messages.Any(m => m.SideId == "blue" && m.Level == MessageLevel.Routine && m.Text.StartsWith("Intelligence report")), "notice and routine lines");
    }

    // --- The schedule -------------------------------------------------------------------------------------------------------------------------

    // Reports made over `days` of hourly looks (the clock moved by hand: nothing sails by itself), the enemy kept as `activity` sets it each hour.
    // (Counted by the player's lines, as the book keeps only the last 200.)
    private static int ReportsOver(CampaignSim sim, double days, Action<CampaignSim> activity)
    {
        int Told() => sim.State.Messages.Count(m => m.SideId == "blue" && m.Text.StartsWith("Intelligence report"));
        int before = Told();
        DateTime end = sim.State.Now.AddDays(days);
        while (sim.State.Now < end)
        {
            activity(sim);
            sim.GradedReports.Update();
            sim.State.Now = sim.State.Now.AddHours(1);
        }
        return Told() - before;
    }

    // (About 2-4 reports a day per side, seeded, more during enemy activity (sailings, build-ups)) A quiet war: 2-4 a day on average
    // over several games; six groups sailing in the last hours: well more; the same seed, the same reports; the AI side's made by the same rule.
    public static void ReportsComeTwoToFourADayAndMoreWithActivity()
    {
        double quiet = 0, busy = 0;
        int games = 4;
        for (int g = 0; g < games; g++)
        {
            CampaignSim sim = World(seed: 7000 + g);
            AtSea(sim, 0);
            Quiet(sim);
            Assert.True(sim.GradedReports.Activity("red") == 0 && Math.Abs(sim.GradedReports.RatePerDay("red") - IntelReports.BasePerDay) < 1e-9, "(quiet: the base rate)");
            quiet += ReportsOver(sim, 20, s => { }) / 20.0;
            List<TaskForce> sailing = Enumerable.Range(0, 6).Select(i => AtSea(sim, i, 1)).Distinct().ToList();
            busy += ReportsOver(sim, 20, s =>
            {
                foreach (TaskForce t in sailing)
                    t.SailedAt = s.State.Now.AddHours(-1);
            }) / 20.0;
            Assert.True(sim.GradedReports.Activity("red") == sailing.Count, $"(each group sailed lately counts: {sim.GradedReports.Activity("red")})");
            Assert.True(sim.State.IntelReports.Of("red").Reports.Count > 0, "the AI side's reports made too");
        }
        quiet /= games;
        busy /= games;
        Console.WriteLine($"    quiet {quiet:0.00} a day, busy {busy:0.00} a day");
        Assert.True(quiet >= 2 && quiet <= 4, $"2-4 a day in a quiet war ({quiet:0.00})");
        Assert.True(busy > quiet + 1.5, $"more while the enemy sails ({busy:0.00} against {quiet:0.00})");
        // Seeded: the same game, the same reports.
        string Run(int seed)
        {
            CampaignSim sim = World(seed: seed);
            AtSea(sim, 0);
            Quiet(sim);
            ReportsOver(sim, 4, s => { });
            return string.Join("|", sim.State.IntelReports.Of("blue").Reports.Select(r => $"{r.At:o}:{r.Grade}:{r.Text}"));
        }
        Assert.True(Run(42) == Run(42) && Run(42) != Run(43), "the same seed, the same reports; another, others");
    }

    // (SAR prisoners' PendingIntel turning into one, marked Used) A prisoner's pending intelligence becomes one interrogation
    // report at the next hour, graded B-C 2-3, marked used; never twice.
    public static void APrisonersIntelligenceBecomesAReport()
    {
        CampaignSim sim = World();
        AtSea(sim, 0);
        var pending = new PendingIntel { SideId = "blue", AboutSideId = "red", SourceClass = "Udaloy", Battle = 77, At = sim.State.Now, Roll = 0.01, PrisonerId = 5 };
        sim.State.Sar.PendingIntel.Add(pending);
        int before = sim.State.IntelReports.Of("blue").Reports.Count(r => r.Source == "Interrogation");
        sim.GradedReports.Update();
        List<IntelReport> made = sim.State.IntelReports.Of("blue").Reports.Where(r => r.Source == "Interrogation").ToList();
        Assert.True(pending.Used && made.Count == before + 1, $"one report, the record used ({made.Count - before})");
        Assert.True(made.Last().Reliability >= 1 && made.Last().Reliability <= 2 && made.Last().Credibility >= 2 && made.Last().Credibility <= 3, $"graded B-C 2-3 ({made.Last().Grade})");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.GradedReports.Update();
        Assert.True(sim.State.IntelReports.Of("blue").Reports.Count(r => r.Source == "Interrogation") == made.Count, "never twice");
    }

    // --- Area reports -------------------------------------------------------------------------------------------------------------------------

    // (A graded DATUM AREA on the map (circle/area sized by grade, never a firm contact) that ages and expires like datums/contacts;
    // a wrong report's area holds nothing or is misplaced) An A1 report's circle 25 nm, an F6's 150 nm (1.4x vague); a right one holds its
    // group, a wrong one misplaces it or tells of none; the ring among the map's datums, fading, gone after 12 h; never a contact.
    public static void AnAreaReportsDatumIsSizedByItsGradeAndAges()
    {
        CampaignSim sim = World();
        TaskForce enemy = AtSea(sim, 0);
        SideIntel blue = sim.State.IntelOf("blue");
        int contacts = blue.Contacts.Count;
        int right = 0, wrong = 0;
        foreach (var (grade, band) in new[] { ((0, 1), 0), ((2, 3), 2), ((5, 6), 5) })
            for (int i = 0; i < 200; i++)
            {
                IntelReport report = sim.GradedReports.Make("blue", "red", new Random(i), "HUMINT", kind: ReportKind.GroupAtSea, grade: grade);
                Assert.True(report != null && report.Band == band, "(made)");
                Contact area = blue.ReportAreas.Single(a => a.MoverId == -report.Id);
                double expected = report.Submarine ? area.DatumOuterNm : IntelReports.RadiusByBand[band] * (report.Vague ? IntelReports.VagueArea : 1);
                Assert.True(!report.Submarine || area.DatumOuterNm >= IntelReports.SubmarineAreaNm, "a submarine's ring 150 nm at least");
                Assert.True(Math.Abs(area.DatumOuterNm - expected) < 1e-9 && area.IsCircle && area.DatumOf == DatumKind.Report && area.Source == report.Grade,
                    $"{report.Grade}: a {expected:0} nm ring ({area.DatumOuterNm:0})");
                double off = GeoPoint.DistanceNm(area.DatumFrom, enemy.Position);
                if (!report.Wrong)
                {
                    right++;
                    Assert.True(report.MoverId == enemy.Id && off <= area.DatumOuterNm + 10, $"right: the group inside ({off:0} of {area.DatumOuterNm:0} nm)");
                }
                else
                {
                    wrong++;
                    Assert.True(report.MoverId == 0 || off > area.DatumOuterNm * 1.2, $"wrong: none, or misplaced ({off:0} of {area.DatumOuterNm:0} nm)");
                }
            }
        Assert.True(right > 0 && wrong > 0, "(both kinds)");
        Assert.True(blue.Contacts.Count == contacts, "never a firm contact");
        Assert.True(IntelReports.RadiusByBand[0] == 25 && IntelReports.RadiusByBand[5] == 150, "25 nm to 150 nm");
        // Aging: shown, fading, then dropped.
        blue.ReportAreas.Clear();
        IntelReport one = sim.GradedReports.Make("blue", "red", new Random(1), "HUMINT", kind: ReportKind.GroupAtSea, grade: (1, 2));
        Contact ring = blue.ReportAreas.Single();
        Assert.True(ContactMarkers.Datums(sim.State).Contains(ring) && IntelReports.Visibility(ring, sim.State.Now) == 1, "drawn at once, full");
        Assert.True(ContactMarkers.DatumName(ring) == $"Reported surface group ({one.Grade})", ContactMarkers.DatumName(ring));
        sim.State.Now = sim.State.Now.AddHours(6);
        Assert.True(Math.Abs(IntelReports.Visibility(ring, sim.State.Now) - 0.5) < 1e-6 && ContactMarkers.Datums(sim.State).Contains(ring), "half faded at 6 h");
        sim.State.Now = sim.State.Now.AddHours(6.5);
        sim.GradedReports.Update();
        Assert.True(!blue.ReportAreas.Contains(ring) && !ContactMarkers.Datums(sim.State).Contains(ring), "gone after 12 h");
        Assert.True(!ContactMarkers.HeldAsDatum(sim.State, enemy.Id), "it hides no contact");
    }

    // --- Intentions ---------------------------------------------------------------------------------------------------------------------------

    // ((Rework G3) The three stages, each weighed once, with every roll made sure: gathering in port, sailed, imminent. The last is a notice and
    // stops the fast-forward; each is a graded report with a circle on the map.)
    public static void ALandingIsWarnedOfInThreeStages()
    {
        double[] chances = IntelReports.LandingChances.ToArray();
        for (int i = 0; i < chances.Length; i++)
            IntelReports.LandingChances[i] = 1;
        try
        {
            CampaignSim sim = World();
            Quiet(sim);
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            sim.AI.Memory("red").Tasks.Clear();
            sim.State.IntelReports ??= new ReportBook();
            BaseDefinition gathering = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.NavalBase);
            sim.State.AiSides["red"].EscortWait[gathering.id] = sim.State.Now;
            sim.GradedReports.Update();
            List<IntelReport> Warnings() => sim.State.IntelReports.Of("blue").Reports.Where(r => r.LandingStage > 0).ToList();
            Assert.True(Warnings().Count == 1 && Warnings()[0].LandingStage == 1 && Warnings()[0].Text.Contains("landing watch") && Warnings()[0].AreaNm > 0, string.Join("; ", Warnings().Select(r => r.Text)));
            TaskForce landing = AtSea(sim, 0);
            BaseDefinition target = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase);
            landing.Position = GeoPoint.Offset(sim.State.Position(target), 90, 2000);
            sim.State.AiSides["red"].Tasks.Add(new InvasionTask { Id = 99002, MoverId = landing.Id, BaseId = target.id });
            sim.State.IntelReports.NextTick = default;
            sim.GradedReports.Update();
            Assert.True(Warnings().Count(r => r.LandingStage == 2) == 1 && Warnings().Count == 2, string.Join("; ", Warnings().Select(r => r.Text)));
            IntelReport sailed = Warnings().Single(r => r.LandingStage == 2);
            Assert.True(sailed.Text.Contains("landing warning") && (sailed.BaseId == target.id || sailed.Wrong), sailed.Text);
            sim.State.IntelReports.NextTick = default;
            sim.GradedReports.Update();
            Assert.True(Warnings().Count == 2, "each stage once");
            landing.Position = GeoPoint.Offset(sim.State.Position(target), 90, 60);
            sim.State.IntelReports.NextTick = default;
            sim.GradedReports.Update();
            IntelReport imminent = Warnings().Single(r => r.LandingStage == 3);
            Assert.True(imminent.Notice && imminent.Text.Contains("landing imminent"), imminent.Text);
            SideMessage told = sim.State.Messages.Last(m => m.Text.Contains("landing imminent"));
            Assert.True(told.Stop == FastForwardStop.BaseThreatened && told.Level == MessageLevel.Notice, $"{told.Stop}, {told.Level}");
            Assert.True(sim.State.IntelOf("blue").ReportAreas.Count(a => a.DatumOf == DatumKind.Report) >= 3, "circles on the map");
        }
        finally
        {
            chances.CopyTo(IntelReports.LandingChances, 0);
        }
    }

    // ((Rework G3) Graded as any report: wrong ones at their band's share name another base, and never say "no signs".)
    public static void ALandingWarningCanBeWrong()
    {
        CampaignSim sim = World();
        BaseDefinition target = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase);
        TaskForce landing = AtSea(sim, 0);
        landing.Position = GeoPoint.Offset(sim.State.Position(target), 90, 2000);
        int wrong = 0, made = 0;
        for (int seed = 1; seed <= 300; seed++)
        {
            sim.State.GroupSeed = seed;
            sim.State.AiSides["red"].Tasks.RemoveAll(t => t is InvasionTask);
            sim.State.AiSides["red"].Tasks.Add(new InvasionTask { Id = 99100 + seed, MoverId = landing.Id, BaseId = target.id });
            sim.State.IntelReports = new ReportBook();
            sim.GradedReports.Update();
            foreach (IntelReport r in sim.State.IntelReports.Of("blue").Reports.Where(r => r.LandingStage == 2))
            {
                made++;
                wrong += r.Wrong ? 1 : 0;
                Assert.True(r.Wrong ? r.BaseId != target.id : r.BaseId == target.id, $"{r.Wrong}: {r.Text}");
                Assert.True(Invasions.Landable(sim.State.Base(r.BaseId)), $"a place a landing could go: {r.Text}");
                Assert.True(!r.Text.Contains("no signs"), r.Text);
            }
        }
        Console.WriteLine($"    {made} learnt of 300, {wrong} wrong");
        Assert.True(made > 150 && made < 270 && wrong > 10 && wrong < made / 2, $"{made} learnt, {wrong} wrong");
    }

    // (Hints of the side AI's war-plan next objective (area and rough timing) from its real plan (wrong ones point elsewhere)) A red
    // landing under way for Sasebo: the AI's real objective; an A1 report names it nearly always, its time near the landing's sailing time; a
    // wrong one names another of our bases.
    public static void AnIntentionReportPointsAtTheRealObjective()
    {
        CampaignSim sim = World();
        TaskForce landing = AtSea(sim, 0);
        BaseDefinition target = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase);
        sim.State.AiSides["red"].Tasks.Add(new InvasionTask { Id = 99001, MoverId = landing.Id, BaseId = target.id });
        var truth = sim.GradedReports.TrueObjective("red");
        Assert.True(truth != null && truth.Value.Target == target && truth.Value.What == "a landing", "the AI's real objective: its landing's");
        int right = 0, all = 0;
        for (int i = 0; i < 300; i++)
        {
            IntelReport report = sim.GradedReports.Make("blue", "red", new Random(i), "HUMINT", kind: ReportKind.Intention, grade: (0, 1));
            all++;
            if (report.BaseId == target.id)
            {
                right++;
                Assert.True(!report.Wrong && report.Text.Contains(target.name), report.Text);
            }
            else
                Assert.True(report.Wrong && (report.BaseId == null ? report.Text.Contains("no signs") : sim.State.OwnerOf(report.BaseId) == "blue"),
                    $"a wrong one: another of ours, or no signs of an offensive (R4) ({report.Text})");
        }
        Assert.True(right / (double)all > 0.93, $"right nearly always at A1 ({right}/{all})");
        int elsewhere = Enumerable.Range(0, 300).Select(i => sim.GradedReports.Make("blue", "red", new Random(5000 + i), "SIGINT", kind: ReportKind.Intention, grade: (4, 5)))
            .Count(r => r.BaseId != target.id);
        Assert.True(elsewhere > 300 * 0.4, $"an E5 often points elsewhere ({elsewhere}/300)");
        // (R1) A capital group covering the landing points at the same target; a landing gathering in port for its escort: that port.
        var cover = new CoverLandingTask { Id = 99002, MoverId = AtSea(sim, 1).Id, LandingId = landing.Id };
        sim.State.AiSides["red"].Tasks.RemoveAll(t => t.Id == 99001);
        sim.State.AiSides["red"].Tasks.Add(cover);
        sim.State.AiSides["red"].EscortWait.Clear();
        Assert.True(sim.GradedReports.TrueObjective("red") == null, "(a cover task with no landing under way: nothing)");
        sim.State.AiSides["red"].Tasks.Add(new InvasionTask { Id = 99001, MoverId = landing.Id, BaseId = target.id });
        sim.State.AiSides["red"].Tasks.Remove(cover);
        sim.State.AiSides["red"].Tasks.Insert(0, cover);
        Assert.True(sim.GradedReports.TrueObjective("red")?.Target == target, "a covering group's landing's target");
        sim.State.AiSides["red"].Tasks.RemoveAll(t => t.Id == 99001 || t.Id == 99002);
        Assert.True(sim.GradedReports.TrueObjective("red") == null, "no real plan: none (the campaign's warPlan is the player's orders, never read)");
        sim.State.AiSides["red"].EscortWait["vladivostok"] = sim.State.Now;
        var gathering = sim.GradedReports.TrueObjective("red");
        Assert.True(gathering != null && gathering.Value.Gathering && gathering.Value.Target.id == "vladivostok", "a landing gathering at Vladivostok");
        IntelReport told = sim.GradedReports.Make("blue", "red", new Random(3), "HUMINT", kind: ReportKind.Intention, grade: (0, 1));
        Assert.True(told.Text.Contains("landing force is gathering at") || told.Wrong, told.Text);
        // With no real plan: an A-C source says "no signs", never guesses (R4); a D-F one guesses, or says "no signs".
        sim.State.AiSides["red"].EscortWait.Clear();
        int guesses = 0;
        for (int i = 0; i < 100; i++)
        {
            IntelReport c3 = sim.GradedReports.Make("blue", "red", new Random(i), "HUMINT", kind: ReportKind.Intention, grade: (2, 3));
            Assert.True(c3 != null && !c3.Guess && c3.Text.Contains("no signs of an enemy offensive"), $"a C source: no signs ({c3?.Text})");
            IntelReport d4 = sim.GradedReports.Make("blue", "red", new Random(i), "HUMINT", kind: ReportKind.Intention, grade: (3, 4));
            Assert.True(d4.Guess || d4.Text.Contains("offensive"), $"a D source's guess or no signs ({d4.Text})");
            guesses += d4.Guess ? 1 : 0;
        }
        Assert.True(guesses > 50, $"(mostly guesses at D4: {guesses})");
    }

    // ((R3) A submarine report: always vague and wide, whatever its grade.)
    public static void SubmarineReportsAreAlwaysVagueAndWide()
    {
        CampaignSim sim = World();
        TaskForce boat = sim.State.TaskForces.FirstOrDefault(t => t.SideId == "red" && t.Ships.Count > 0 && t.Ships.All(s => sim.Catalog.IsSubmarine(s.UnitIni)));
        Assert.True(boat != null, "(a red submarine group)");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "red" && t != boat))
            t.PortId ??= "vladivostok";
        boat.PortId = null;
        boat.Position = new GeoPoint(38, 134);
        boat.SailedAt = sim.State.Now.AddHours(-2);
        boat.SailedFrom = "vladivostok";
        for (int i = 0; i < 50; i++)
        {
            IntelReport r = sim.GradedReports.Make("blue", "red", new Random(i), "SIGINT", kind: ReportKind.GroupAtSea, grade: (0, 1));
            Assert.True(r.Submarine && r.AreaNm >= IntelReports.SubmarineAreaNm && r.Text.Contains("submarine activity in the area of") && !r.Text.Contains("heading"), r.Text);
        }
    }

    // (The leak test) Within a band, a wrong report's wording is drawn as a right one's: "about", "sailed from", a heading, the vague
    // forms, submarines and the category come at the same rates (within 6 points) for right and wrong reports.
    public static void AReportsWordingNeverGivesAwayWhetherItIsWrong()
    {
        CampaignSim sim = World(traits: true);
        for (int i = 0; i < 6; i++)
        {
            TaskForce t = AtSea(sim, i, i % 2 == 0 ? 3 : 40);
            if (i % 3 != 0)
                t.Route.Add(new RoutePoint { Point = GeoPoint.Offset(t.Position, 60 * i, 200) });
        }
        BaseDefinition target = sim.State.Definition.bases.First(b => sim.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase);
        sim.State.AiSides["red"].Tasks.Add(new InvasionTask { Id = 99001, MoverId = AtSea(sim, 0, 3).Id, BaseId = target.id });
        var features = new (string Name, Func<IntelReport, bool> Has)[]
        {
            // ("about": the count's hedge, not an intentions report's "within about N hours", whose share follows the "no signs" a wrong report
            // with a plan may give, R4; that phrase is weighed against no-plan reports in WhetherTheEnemyHasAPlanNeverShowsInTheWording.)
            ("about", r => System.Text.RegularExpressions.Regex.IsMatch(r.Text, @"(?<!within )about ")), ("sailed from", r => r.Text.Contains("sailed from")), ("heading", r => r.Text.Contains(", heading ")),
            // ((Rework P8, package T4) Its vague forms' "believed to be", not a named report's ", believed to be under <rank> <name>.": by the
            // rule only a TRUE report names a man he has met (KnownFacesTests.AFalseReportNamesNoOne), so that clause is left out here.)
            ("vague", r => r.Text.Contains("an enemy naval force") || r.Text.Contains("unusual activity") || r.Text.Replace(", believed to be under ", " ").Contains("believed to be")),
            ("submarine", r => r.Text.Contains("submarine activity")), ("group", r => r.Kind == ReportKind.GroupAtSea), ("base", r => r.Kind == ReportKind.BaseActivity),
            ("intention", r => r.Kind == ReportKind.Intention), ("dossier", r => r.Kind == ReportKind.Dossier), ("posting", r => r.Text.Contains("has taken command")),
            ("within", r => r.Text.Contains("within ")),
        };
        // (A1 and B2 too, with enough reports for some 400 wrong ones: their dossier facts are never wrong (false
        // facts only from low grades, Wrong cleared), so dossier reports are left out of both sets there.)
        foreach (var (grade, count) in new[] { ((0, 1), 24000), ((1, 2), 9000), ((2, 3), 6000), ((3, 4), 6000), ((5, 6), 6000) })
        {
            bool high = Math.Max(grade.Item1, grade.Item2 - 1) < 2;
            var right = new List<IntelReport>();
            var wrong = new List<IntelReport>();
            for (int i = 0; i < count; i++)
                if (sim.GradedReports.Make("blue", "red", new Random(grade.Item1 * 100000 + i), "SIGINT", grade: grade) is IntelReport r && !(high && r.Kind == ReportKind.Dossier))
                    (r.Wrong ? wrong : right).Add(r);
            Assert.True(right.Count > 300 && wrong.Count > 300, $"(enough of both at {grade}: {right.Count}, {wrong.Count})");
            foreach (var (name, has) in features)
            {
                if (high && name is "dossier" or "posting")
                    continue;
                double a = right.Count(has) / (double)right.Count, b = wrong.Count(has) / (double)wrong.Count;
                Console.WriteLine($"    {IntelReport.GradeOf(grade.Item1, grade.Item2)} {name}: right {a:P1}, wrong {b:P1}");
                Assert.True(Math.Abs(a - b) <= 0.06, $"{IntelReport.GradeOf(grade.Item1, grade.Item2)} '{name}': right {a:P1}, wrong {b:P1} ({right.Count}/{wrong.Count})");
            }
        }
    }

    // ((R4) Whether the AI has a plan never shows in a D-F intentions report's wording ("no signs", a landing
    // gathering, a landing, vague, and the time's buckets: hours, days, the week), on the real East Asia 1985: the plan worlds mixed at
    // GatheringShare, a landing under way 0-600 nm from its target at its landing ships' speed, a landing gathering 0-48 h into its escort's wait;
    // an A-C source's intentions reports come about as often with or without a plan (no plan: "no signs"; with one, its wrong reports sometimes).
    public static void WhetherTheEnemyHasAPlanNeverShowsInTheWording()
    {
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        def.fogOfWar = true;
        NavGrid nav = new NavGrid(Heightmap.Load(def.bounds, TestPaths.Heightmap), def.bounds);
        var catalog = new FixedCatalog();
        CampaignSim Real()
        {
            Commanders.DrawTraits = false;
            var sim = new CampaignSim(StateFactory.Create(def, catalog), nav, catalog);
            sim.Weather.Sample = (p, utc) => default;
            SideAiState ai = sim.AI.Memory("red");
            ai.NextPlan = DateTime.MaxValue;
            ai.Tasks.RemoveAll(t => t is InvasionTask || t is CoverLandingTask);
            ai.EscortWait.Clear();
            return sim;
        }
        CampaignSim none = Real(), landing = Real(), gathering = Real();
        // (A landing under way: a red group with the side's landing ships' mean speed, moved 0-600 nm out from a blue base along the way from
        // red's nearest naval base before each report.)
        var lift = def.ground.lift;
        List<Hull> landers = landing.State.TaskForces.Where(t => t.SideId == "red").SelectMany(t => t.Ships).Where(h => lift.ContainsKey(h.UnitIni)).ToList();
        double knots = landers.Count > 0 ? landers.Average(h => catalog.ShipSpeedKnots(h.UnitIni)) : IntelReports.LandingKnots;
        TaskForce force = landing.State.TaskForces.First(t => t.SideId == "red" && t.Convoy == null && t.Ships.Count > 0);
        force.PortId = null;
        force.SpeedKnots = knots;
        BaseDefinition target = def.bases.First(b => landing.State.OwnerOf(b.id) == "blue" && b.kind == BaseKind.NavalBase);
        GeoPoint redPort = def.bases.Where(b => landing.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.NavalBase).Select(b => landing.State.Position(b))
            .OrderBy(p => GeoPoint.DistanceNm(p, landing.State.Position(target))).First();
        double toward = GeoPoint.BearingDeg(landing.State.Position(target), redPort);
        landing.AI.Memory("red").Tasks.Add(new InvasionTask { Id = 99001, MoverId = force.Id, BaseId = target.id });
        BaseDefinition port = def.bases.First(b => gathering.State.OwnerOf(b.id) == "red" && b.kind == BaseKind.NavalBase);
        Assert.True(none.GradedReports.TrueObjective("red") == null && landing.GradedReports.TrueObjective("red")?.Gathering == false, "(no plan; a landing under way)");
        var features = new (string Name, Func<IntelReport, bool> Has)[]
        {
            ("no signs", r => r.Text.Contains("offensive")), ("gathering", r => r.Text.Contains("gathering")), ("a landing", r => r.Text.Contains("a landing against") || r.Text.Contains("planning a landing")),
            ("vague", r => r.Text.Contains("believed")), ("within", r => r.Text.Contains("within ")), ("hours", r => r.Text.Contains(" hours")),
            ("days", r => System.Text.RegularExpressions.Regex.IsMatch(r.Text, @"within \d+ days")), ("week", r => r.Text.Contains("within the week")),
        };
        foreach (var grade in new[] { (3, 4), (4, 5), (5, 6) })
        {
            List<IntelReport> Run(CampaignSim sim, int n, int seed, Action<Random> vary) => Enumerable.Range(0, n).Select(i =>
            {
                vary?.Invoke(new Random(seed * 7 + i));
                return sim.GradedReports.Make("blue", "red", new Random(seed + i), "HUMINT", kind: ReportKind.Intention, grade: grade);
            }).Where(r => r != null).ToList();
            int total = 6000, gathered = (int)Math.Round(total * IntelReports.GatheringShare);
            List<IntelReport> plan = Run(landing, total - gathered, 1000, r => force.Position = GeoPoint.Offset(landing.State.Position(target), toward, r.NextDouble() * 600))
                .Concat(Run(gathering, gathered, 500000, r =>
                {
                    gathering.AI.Memory("red").EscortWait.Clear();
                    gathering.AI.Memory("red").EscortWait[port.id] = gathering.State.Now.AddHours(-r.NextDouble() * Commander.EscortWaitHours);
                })).ToList();
            List<IntelReport> guess = Run(none, total, 900000, null);
            Assert.True(guess.Count(r => r.Guess) > total / 3, "(guesses made)");
            foreach (var (name, has) in features)
            {
                double a = plan.Count(has) / (double)plan.Count, b = guess.Count(has) / (double)guess.Count;
                Console.WriteLine($"    {IntelReport.GradeOf(grade.Item1, grade.Item2)} {name}: plan {a:P1}, no plan {b:P1}");
                Assert.True(Math.Abs(a - b) <= 0.06, $"{IntelReport.GradeOf(grade.Item1, grade.Item2)} '{name}': plan {a:P1}, no plan {b:P1}");
            }
        }
        // (The guessed landing's target kept for days; a guessed gathering's port the same all day.)
        List<string> Targets(DateTime at)
        {
            none.State.Now = at;
            return Enumerable.Range(0, 300).Select(i => none.GradedReports.Make("blue", "red", new Random(40000 + i), "HUMINT", kind: ReportKind.Intention, grade: (5, 6)))
                .Where(r => r != null && r.Guess && !r.Wrong).Select(r => r.BaseId).Distinct().ToList();
        }
        Assert.True(Targets(def.start.AddHours(1)).Count <= 2, "one guessed landing target and one gathering port at a time");
        // A-C: about as many intentions reports either way; "no signs" with a plan only from wrong ones.
        foreach (var grade in new[] { (0, 1), (1, 2), (2, 3) })
        {
            double Share(CampaignSim sim) => Enumerable.Range(0, 6000).Select(i => sim.GradedReports.Make("blue", "red", new Random(77000 + i), "SIGINT", grade: grade))
                .Where(r => r != null).Average(r => r.Kind == ReportKind.Intention ? 1.0 : 0.0);
            double with = Share(landing), without = Share(none);
            Console.WriteLine($"    {IntelReport.GradeOf(grade.Item1, grade.Item2)} intentions reports: plan {with:P1}, no plan {without:P1}");
            Assert.True(Math.Abs(with - without) <= 0.02, $"{IntelReport.GradeOf(grade.Item1, grade.Item2)}: plan {with:P1}, no plan {without:P1}");
            List<IntelReport> told = Enumerable.Range(0, 2000).Select(i => landing.GradedReports.Make("blue", "red", new Random(88000 + i), "SIGINT", kind: ReportKind.Intention, grade: grade)).ToList();
            Assert.True(told.Where(r => r.Text.Contains("offensive")).All(r => r.Wrong) && (grade.Item1 == 0 || told.Any(r => r.Text.Contains("offensive"))), "with a plan, 'no signs' only from wrong reports");
            Assert.True(Enumerable.Range(0, 200).All(i => none.GradedReports.Make("blue", "red", new Random(i), "SIGINT", kind: ReportKind.Intention, grade: grade) is IntelReport r
                                                         && r.Text.Contains("offensive") && !r.Wrong && !r.Guess), "no plan: 'no signs', never a guess");
        }
    }

    // ((R2) The dossier's "?": his real number of traits less every one listed, true or claimed, never below 0.)
    public static void TheDossiersQuestionMarksHideAClaimsTruth()
    {
        var person = new CommanderPerson();
        person.Personality.Add("aggressive");
        person.Flaws.Add("reckless");
        var dossier = new Dossier();
        Assert.True(IntelReports.UnknownTraits(person, dossier) == 2, "two unknown");
        dossier.Traits.Add(new DossierTrait { Trait = "cautious", True = false });
        Assert.True(IntelReports.UnknownTraits(person, dossier) == 1, "a false claim counts as listed");
        dossier.Traits.Add(new DossierTrait { Trait = "aggressive", True = true });
        dossier.Traits.Add(new DossierTrait { Trait = "methodical", True = false });
        Assert.True(IntelReports.UnknownTraits(person, dossier) == 0, "never below 0");
    }

    // --- Enemy commanders ---------------------------------------------------------------------------------------------------------------------

    // (The enemy side's fleets, sectors and big task forces get named commanders from national name lists) Every red fleet and
    // sector of East Asia a post with a commander of its navy (the Pacific Fleet Soviet, the PLAN fleets Chinese, family name first), at its rank;
    // every big red group one, of its flag's navy; a small group none; the draws seeded, the player's own draws unchanged.
    public static void EnemyCommandersArePostedWithNationalNames()
    {
        CampaignSim sim = World();
        EnemyCommand command = sim.State.EnemyCommand;
        CommanderBook book = Commanders.Book(sim.State);
        foreach (FleetDefinition fleet in Pacific.fleets.Where(f => f.side == "red"))
        {
            EnemyPost post = command.Post($"fleet:{fleet.id}");
            CommanderPerson p = EnemyCommanders.PersonOf(sim.State, post);
            Assert.True(p != null && p.Navy == fleet.navy && p.RankKey == CommanderBook.ViceAdmiral && p.Post == fleet.name, $"{fleet.name}: a {fleet.navy} Vice Admiral ({p?.Navy})");
            NavyDefinition navy = book.Navy(p.Navy);
            Assert.True(navy.first.Contains(p.First) && navy.last.Contains(p.Last) && p.FamilyFirst == navy.familyFirst, $"{p.Name}: his navy's names");
        }
        Assert.True(Commanders.Title(sim.State, EnemyCommanders.PersonOf(sim.State, command.Post("fleet:pacific_fleet"))).StartsWith("Adm. "), "a Soviet fleet's Admiral");
        List<EnemyPost> sectors = command.Posts.Where(p => p.Kind == EnemyPost.SectorKind).ToList();
        Assert.True(sectors.Count == Pacific.sectors.Count(s => s.FleetOf("red") != null) && sectors.All(s => EnemyCommanders.PersonOf(sim.State, s)?.RankKey == CommanderBook.RearAdmiral),
            $"each red sector a Rear Admiral ({sectors.Count})");
        foreach (TaskForce group in sim.State.TaskForces.Where(t => t.SideId == "red"))
        {
            CommanderPerson p = EnemyCommanders.OfGroup(sim.State, group.Id);
            bool big = EnemyCommanders.Big(sim.State, sim.Catalog, group);
            Assert.True(big == (p != null), $"{group.Name}: a commander only for a big group ({group.Ships.Count} ships)");
            if (p != null)
                Assert.True(p.Navy == (book.NavyOfNation(group.Nation) ?? book.navies[0]).id && p.Post == group.Name, $"{group.Name}: of its flag's navy ({group.Nation}: {p.Navy})");
        }
        Assert.True(command.Staff.People.All(p => p.Status == CommanderStatus.Active) && command.Staff.People.Count == command.Posts.Count, "one a post, all at their posts");
        Assert.True(sim.State.TaskForces.Any(t => t.SideId == "red" && EnemyCommanders.OfGroup(sim.State, t.Id) != null), "(some big red group)");
        // Seeded, and the player's commanders as without them.
        CampaignSim again = World();
        Assert.True(string.Join(",", again.State.EnemyCommand.Staff.People.Select(p => p.Name)) == string.Join(",", command.Staff.People.Select(p => p.Name)), "the same game, the same names");
        Assert.True(Commanders.StaffOf(sim.State).People.All(p => command.Staff.People.All(e => !ReferenceEquals(e, p))), "apart from the player's staff");
        // The Hold the Gap navies now listed.
        foreach (string nation in new[] { "DDR", "Poland", "Bulgaria", "Romania", "Egypt", "Syria", "Soviet", "China" })
            Assert.True(book.NavyOfNation(nation) != null, $"{nation}'s navy listed");
    }

    // (Replacement on loss/capture as the player's) The red flagship of a big group sunk in a battle: her commander lost, the post
    // vacant, a new commander after the hour; the group merged away: its commander to the reserve, its post gone.
    public static void AnEnemyCommanderIsReplacedOnLoss()
    {
        CampaignSim sim = World();
        TaskForce enemy = sim.State.TaskForces.First(t => t.SideId == "red" && EnemyCommanders.OfGroup(sim.State, t.Id) != null && t.Ships.Count >= 2);
        EnemyPost post = sim.State.EnemyCommand.PostOfGroup(enemy.Id);
        CommanderPerson first = EnemyCommanders.PersonOf(sim.State, post);
        Hull flagship = enemy.Ships.First(h => h.Id == post.FlagshipHullId);
        var plan = new BattlePlan { Engagement = new Engagement { Id = 4242, Point = enemy.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now } };
        plan.Units.Add(new BattleUnit { Tag = "f", SideId = "red", TaskForce = enemy, Hull = flagship, UnitIni = flagship.UnitIni, Kind = BattleUnitKind.Ship });
        EnemyCommanders.AfterBattle(sim.State, sim.Catalog, plan, new HashSet<string> { "f" });
        Assert.True(first.Status == CommanderStatus.Lost && post.PersonId == 0 && first.Career.Last().Ended.StartsWith("lost with"), "lost with his flagship, the post vacant");
        sim.State.Now = sim.State.Now.AddMinutes(30);
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        Assert.True(post.PersonId == 0, "vacant within the hour");
        sim.State.Now = sim.State.Now.AddMinutes(31);
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        CommanderPerson next = EnemyCommanders.PersonOf(sim.State, post);
        Assert.True(next != null && next.Id != first.Id && next.Navy == first.Navy, "a new commander after the hour, of the same navy");
        // The group gone: its commander to the reserve, the post gone.
        sim.State.TaskForces.Remove(enemy);
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        Assert.True(next.Status == CommanderStatus.Reserve && sim.State.EnemyCommand.PostOfGroup(enemy.Id) == null, "group gone: reserve, no post");
    }

    // (A CapturedCommander records the real enemy person (PersonId) and removes/replaces him) A capture: Captured, the post
    // vacant then filled after the hour, the captors' dossier met with three traits (all of his when fewer); an older record (PersonId 0) kept.
    public static void ACaptureRecordsTheRealPersonAndReplacesHim()
    {
        CampaignSim sim = World(traits: true);
        TaskForce enemy = sim.State.TaskForces.First(t => t.SideId == "red" && EnemyCommanders.OfGroup(sim.State, t.Id) != null);
        EnemyPost post = sim.State.EnemyCommand.PostOfGroup(enemy.Id);
        CommanderPerson him = EnemyCommanders.PersonOf(sim.State, post);
        var snapshot = new Dictionary<int, int>();
        var plan = new BattlePlan { Engagement = new Engagement { Id = 1 } };
        plan.Units.Add(new BattleUnit { Tag = "x", SideId = "red", TaskForce = enemy });
        EnemyCommanders.Snapshot(sim.State, plan, snapshot);
        Assert.True(snapshot.TryGetValue(enemy.Id, out int id) && id == him.Id, "the snapshot holds him by his group");
        EnemyCommanders.Capture(sim.State, him, "blue", "Kirov");
        Assert.True(him.Status == CommanderStatus.Captured && post.PersonId == 0 && him.Career.Last().Ended == "captured when Kirov was lost", "captured, the post vacant");
        Dossier dossier = sim.State.IntelReports.Of("blue").Dossiers[him.Id];
        int traits = him.Traits.Count();
        Assert.True(dossier.Met && dossier.MetHow == "captured" && dossier.Traits.Count == Math.Min(IntelReports.CaptureReveals, traits) && dossier.Traits.All(t => t.True && him.Has(t.Trait)),
            $"met, {Math.Min(3, traits)} of his {traits} traits learnt ({dossier.Traits.Count})");
        sim.State.Now = sim.State.Now.AddHours(1.1);
        EnemyCommanders.Sync(sim.State, sim.Catalog);
        Assert.True(EnemyCommanders.PersonOf(sim.State, post) is CommanderPerson relief && relief.Id != him.Id && him.Status == CommanderStatus.Captured, "replaced after the hour");
        // An older save's record (PersonId 0) round-trips.
        sim.State.Sar.Commanders.Add(new CapturedCommander { CaptorSideId = "blue", FromSideId = "red", Title = "the commander of Old Group", TaskForceId = 3, PersonId = 0 });
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "O5", CampaignTime = sim.State.Now, PlayerSideId = "blue" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.Sar.Commanders.Any(c => c.PersonId == 0 && c.Title == "the commander of Old Group")
                    && loaded.EnemyCommand.Staff.Person(him.Id)?.Status == CommanderStatus.Captured, $"saved and loaded ({refused})");
    }

    // --- Dossiers -----------------------------------------------------------------------------------------------------------------------------

    // (Name and post known when first met; each trait revealed by evidence: battles against his forces (a chance per battle),
    // graded reports (a wrong one may claim a trait he doesn't have, only for low grades), a captured officer) Met by a battle against his
    // group, a trait learnt in about 30 % of battles; met by his group held identified; an A1 dossier report true, an E5's sometimes false;
    // the AI side's dossier on the player's commanders by the same battles.
    public static void DossiersAreLearntByBattleReportAndCapture()
    {
        CampaignSim sim = World(traits: true);
        TaskForce enemy = sim.State.TaskForces.First(t => t.SideId == "red" && EnemyCommanders.OfGroup(sim.State, t.Id) is CommanderPerson p && p.Traits.Any());
        CommanderPerson him = EnemyCommanders.OfGroup(sim.State, enemy.Id);
        TaskForce ours = sim.State.TaskForces.First(t => t.SideId == "blue" && Commanders.PersonOf(sim.State, sim.State.Command.NodeOf(t.Id)) != null);
        SideReports blue = sim.State.IntelReports.Of("blue");
        Assert.True(!blue.Dossiers.ContainsKey(him.Id), "(not met at the start)");
        int revealed = 0, battles = 400;
        for (int i = 0; i < battles; i++)
        {
            blue.Dossiers.Remove(him.Id);
            var plan = new BattlePlan { Engagement = new Engagement { Id = 60000 + i, Point = enemy.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now } };
            plan.Units.Add(new BattleUnit { Tag = "e", SideId = "red", TaskForce = enemy });
            plan.Units.Add(new BattleUnit { Tag = "o", SideId = "blue", TaskForce = ours });
            IntelReports.BattleEvidence(sim.State, plan);
            Dossier d = blue.Dossiers[him.Id];
            Assert.True(d.Met && d.MetHow == "battle", "met in the battle");
            revealed += d.Traits.Count;
            Assert.True(d.Traits.Count <= 1 && d.Traits.All(t => t.True && t.Source == "battle"), "at most one true trait a battle");
        }
        double share = revealed / (double)battles;
        Assert.True(share > 0.24 && share < 0.36, $"about 30 % of battles show a trait ({share:P1})");
        CommanderPerson mine = Commanders.PersonOf(sim.State, sim.State.Command.NodeOf(ours.Id));
        Assert.True(sim.State.IntelReports.Of("red").Dossiers.TryGetValue(mine.Id, out Dossier theirs) && theirs.Met, "the AI side met the player's commander (data)");

        // Met by his group held identified at the hourly look.
        blue.Dossiers.Remove(him.Id);
        sim.State.IntelOf("blue").Contacts[enemy.Id] = new Contact { MoverId = enemy.Id, Identified = true, LastSeen = sim.State.Now, Position = enemy.Position };
        sim.GradedReports.Update();
        Assert.True(blue.Dossiers.TryGetValue(him.Id, out Dossier seen) && seen.Met && seen.MetHow == "contact", "met when his group is identified");

        // Reports: an A1's facts are true; an E5's may claim a trait he doesn't have.
        int falseHigh = 0, falseLow = 0, low = 0;
        for (int i = 0; i < 400; i++)
        {
            IntelReport high = sim.GradedReports.Make("blue", "red", new Random(i), "HUMINT", kind: ReportKind.Dossier, grade: (0, 1));
            if (high?.Trait != null && !EnemyCommanders.Of(sim.State).Staff.Person(high.PersonId).Has(high.Trait))
                falseHigh++;
            IntelReport e5 = sim.GradedReports.Make("blue", "red", new Random(9000 + i), "SIGINT", kind: ReportKind.Dossier, grade: (4, 5));
            if (e5?.Trait != null)
            {
                low++;
                if (!EnemyCommanders.Of(sim.State).Staff.Person(e5.PersonId).Has(e5.Trait))
                {
                    falseLow++;
                    Assert.True(e5.Wrong && blue.Dossiers[e5.PersonId].Traits.Any(t => t.Trait == e5.Trait && !t.True && t.Grade == e5.Grade), "a false claim kept with its grade");
                }
            }
        }
        Assert.True(falseHigh == 0, $"an A1 never claims a false trait ({falseHigh})");
        Assert.True(falseLow > 0, $"an E5 sometimes does ({falseLow} of {low})");
        Assert.True(blue.Dossiers.Values.Any(d => d.Traits.Any(t => t.Source == "report" && t.True)), "true traits learnt from reports");
    }

    // --- The AI side, saves, cost -------------------------------------------------------------------------------------------------------------

    // (The AI side's reports are generated and stored (data now) but NOT used by the AI until package P) Its reports and areas made
    // and kept; its picture (contacts, datums, bases, spotted) untouched, nothing told; no code of the side AI reads them.
    public static void TheAiSidesReportsAreStoredNotUsed()
    {
        CampaignSim sim = World();
        TaskForce ours = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Count > 1);
        ours.PortId = null;
        ours.Position = new GeoPoint(33, 138);
        SideIntel red = sim.State.IntelOf("red");
        string Picture() => string.Join(";", red.Contacts.Select(c => $"{c.Key}@{c.Value.LastSeen:o}")) + "|" + red.Datums.Count + "|" + red.Bases.Count + "|" + red.Spotted.Count + "|" + red.Reveals.Count;
        string before = Picture();
        int messages = sim.State.Messages.Count(m => m.SideId == "red");
        for (int i = 0; i < 200; i++)
            sim.GradedReports.Make("red", "blue", new Random(i), "SIGINT");
        Assert.True(sim.State.IntelReports.Of("red").Reports.Count > 100 && red.ReportAreas.Count > 0, "stored, areas too");
        Assert.True(Picture() == before && sim.State.Messages.Count(m => m.SideId == "red") == messages, "its picture untouched, nothing told");
        string core = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "Core"));
        foreach (string file in Directory.GetFiles(Path.Combine(core, "AI"), "*.cs").Concat(Directory.GetFiles(Path.Combine(core, "BattleAI"), "*.cs", SearchOption.AllDirectories)))
        {
            // (Its code, not its comments. (Rework P: aboard on arrival) The cast's one call that seats a commander on a group it adds,
            // EnemyCommanders.Aboard, writes and reads nothing back: traits steering the game master are P8's.)
            string code = string.Join("\n", File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//"))).Replace("EnemyCommanders.Aboard(", "");
            // ((Rework P8, package T: "traits steering the game master are P8's") AI/EnemyStyle alone reads the enemy's own men (their posts and
            // traits: his style); still no report, area nor dossier, and no other AI file reads the enemy command.)
            if (Path.GetFileName(file) == "EnemyStyle.cs")
                code = code.Replace("EnemyCommanders.", "").Replace("EnemyCommand ", "").Replace("state.EnemyCommand", "");
            Assert.True(!code.Contains(".IntelReports") && !code.Contains("ReportAreas") && !code.Contains("EnemyCommand") && !code.Contains("Dossier"),
                $"{Path.GetFileName(file)} reads no report, area, enemy commander nor dossier");
        }
    }

    // (The performance rule) Between hours a step costs two comparisons and allocates nothing; an hourly look, with its reports, is cheap
    // (timed, printed).
    public static void TheScheduleCostsNothingBetweenHours()
    {
        CampaignSim sim = World();
        AtSea(sim, 0);
        sim.GradedReports.Update();
        sim.State.Now = sim.State.Now.AddMinutes(1);
        sim.GradedReports.Update();
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
            sim.GradedReports.Update();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(allocated == 0, $"between hours: {allocated} bytes over 1,000 steps");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int h = 0; h < 200; h++)
        {
            sim.State.Now = sim.State.Now.AddHours(1);
            sim.GradedReports.Update();
        }
        double hourly = clock.Elapsed.TotalMilliseconds / 200;
        clock.Restart();
        for (int i = 0; i < 200; i++)
            EnemyCommanders.Sync(sim.State, sim.Catalog);
        double sync = clock.Elapsed.TotalMilliseconds / 200;
        Console.WriteLine($"    an hourly look {hourly:0.000} ms (posts' sync {sync:0.000} ms)");
        Assert.True(hourly < 5 && sync < 5, "cheap enough");
    }
}
