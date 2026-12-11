using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework P7, package U, screens S1-S3: an alert line and the Intelligence screen, an Intelligence
// block) The three screens in their words: the REPORTS tab's warning (its kind tag, its area, its paper's SUBJ, third paragraph and
// footer), the Messages paper's FLASH form and the header's Alerts line, the away report's ENEMY WARNING line and its "5. INTELLIGENCE (n)"
// block (warnings first, at most IntelShown, "And n more"); none with the fog of war off.
internal static class WarningScreenTests
{
    private const string Blue = "blue", Red = "red";

    private static BaseDefinition B(CampaignSim sim, string id) => sim.State.Base(id);

    private static IntelReport Peak(CampaignSim sim, string place = "Sea of Japan") => new IntelReport
    {
        SideId = Blue, AboutSideId = Red, At = sim.State.Now, Reliability = 2, Credibility = 3, Source = "SIGINT", Kind = ReportKind.Intention,
        Warning = WarningKind.Peak, Place = place, Area = sim.State.Position(B(sim, "sasebo")),
        Text = $"Signals intercept: enemy forces are massing against our ships in the {place}, expected within about 12 hours.",
    };

    private static IntelReport Landing(CampaignSim sim, int stage = 2) => new IntelReport
    {
        SideId = Blue, AboutSideId = Red, At = sim.State.Now, Reliability = 1, Credibility = 2, Source = "HUMINT", Kind = ReportKind.Intention,
        Warning = WarningKind.Landing, LandingStage = stage, BaseId = "sasebo", Area = sim.State.Position(B(sim, "sasebo")), AreaNm = 120,
        Text = stage >= 3 ? "Agent report: landing imminent. A landing at Sasebo is expected within about 6 hours."
            : "Agent report: landing warning. The enemy is preparing a landing against Sasebo, expected within about 20 hours.",
    };

    private static IntelReport Ordinary(CampaignSim sim, int reliability = 1, int credibility = 2, string text = "Signals intercept: a surface group of 5 ships sailed from Vladivostok, heading SW.") => new IntelReport
    {
        SideId = Blue, AboutSideId = Red, At = sim.State.Now, Reliability = reliability, Credibility = credibility, Source = "SIGINT", Kind = ReportKind.GroupAtSea,
        Area = sim.State.Position(B(sim, "sasebo")), AreaNm = 120, Text = text,
    };

    // (S1, view 1) A warning's card: the kind tag ("Enemy activity" / "Landing"), its area (a peak's sea area, a landing's circle); a peak's
    // paper: SUBJ "WARNING - ENEMY ACTIVITY, SEA OF JAPAN", its third paragraph, the footer and its note. Any other report as before.
    public static void TheReportsTabMarksAWarning()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.GradedReports.Keep(Ordinary(sim));
        sim.GradedReports.Keep(Landing(sim));
        sim.GradedReports.Keep(Peak(sim));
        List<IntelBoard.ReportLine> lines = IntelBoard.Reports(sim.State);
        IntelBoard.ReportLine peak = lines[0], landing = lines[1], ordinary = lines[2];
        Assert.True(peak.Warning == WarningKind.Peak && peak.KindName == "Enemy activity" && peak.AreaLabel == "Sea of Japan" && peak.AreaNm == 0, $"the peak's card: {peak.KindName}, {peak.AreaLabel}");
        Assert.True(landing.Warning == WarningKind.Landing && landing.KindName == "Landing" && landing.AreaLabel.StartsWith("area R") && landing.AreaLabel.EndsWith("120 nm"),
                    $"the landing's card: {landing.KindName}, {landing.AreaLabel}");
        Assert.True(ordinary.Warning == WarningKind.None && ordinary.KindName == "Group at sea", $"an ordinary card: {ordinary.KindName}");
        IntelBoard.Message paper = IntelBoard.MessageOf(sim.State, peak);
        Assert.True(paper.Subject == "WARNING - ENEMY ACTIVITY, SEA OF JAPAN", paper.Subject);
        Assert.True(paper.Paragraphs.Count == 3 && paper.Paragraphs[2] == "3. (C) THE REPORT NAMES A SEA AREA ONLY. NO GROUP AND NO POSITION IS PLOTTED.", string.Join(" | ", paper.Paragraphs));
        // (The source once.)
        Assert.True(paper.Paragraphs[1] == "2. (S) SIGINT · SIGNALS INTERCEPT: ENEMY FORCES ARE MASSING AGAINST OUR SHIPS IN THE SEA OF JAPAN, EXPECTED WITHIN ABOUT 12 HOURS.",
                    paper.Paragraphs[1]);
        Assert.True(IntelBoard.MessageOf(sim.State, ordinary).Paragraphs[1] == "2. (S) SIGINT · SIGNALS INTERCEPT: A SURFACE GROUP OF 5 SHIPS SAILED FROM VLADIVOSTOK, HEADING SW.",
                    IntelBoard.MessageOf(sim.State, ordinary).Paragraphs[1]);
        Assert.True(IntelBoard.WithoutSourceWords("HUMINT · agent report", "Coastwatchers: a group off the cape.") == "Coastwatchers: a group off the cape.", "other opening words are kept");
        Assert.True(IntelBoard.PeakFooter(peak) == "On the map: the Sea of Japan, graded C3" && paper.Footer == "A warning names a sea area; it draws no circle and points at no group.",
                    $"{IntelBoard.PeakFooter(peak)} / {paper.Footer}");
        Assert.True(IntelBoard.MessageOf(sim.State, landing).Subject == "ENEMY INTENTIONS" && IntelBoard.MessageOf(sim.State, ordinary).Subject == "ENEMY GROUP AT SEA",
                    "a landing's and an ordinary paper as before");
        // ("the Norwegian Sea" names read the same: one "the".)
        Assert.True(IntelBoard.SeaArea("the Norwegian Sea") == "Norwegian Sea" && IntelBoard.SeaArea("Norwegian Sea") == "Norwegian Sea", "a sea area's own \"the\"");
    }

    // (S2, view 2) The Messages paper of a warning: FLASH, the intelligence officer's, SUBJ "ENEMY WARNING"; any other alert as before. The
    // header's Alerts line: "2 warnings · 1 raid"; none with no warning.
    public static void TheMessagesPaperIsAFlashWarning()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.GradedReports.Keep(Landing(sim));
        SideMessage warning = sim.State.Feed.Last();
        IntelBoard.Message paper = MessageLog.PaperOf(sim.State, warning);
        Assert.True(paper.Precedence == NavalMessage.Flash && paper.Subject == "ENEMY WARNING" && paper.From.EndsWith(" N2"), $"{paper.Precedence} {paper.Subject} {paper.From}");
        Assert.True(paper.Paragraphs[0].StartsWith("1. (S) LANDING WARNING, B2: THE ENEMY IS PREPARING A LANDING AGAINST SASEBO"), paper.Paragraphs[0]);
        MessageLog.TodayFigures today = MessageLog.Today(sim.State, sim.State.Now);
        Assert.True(today.Warnings == 1 && MessageLog.AlertsLine(today) == "1 warning", MessageLog.AlertsLine(today));
        SideMessage raid = sim.State.Tell(Blue, "Raid inbound: 12 aircraft heading for Sasebo.", MessageKind.Air, MessageLevel.Alert, null, 0);
        Assert.True(MessageLog.PaperOf(sim.State, raid).Subject == "AIR OPERATIONS" && MessageLog.PaperOf(sim.State, raid).Precedence == NavalMessage.Immediate, "another alert as before");
        sim.GradedReports.Keep(Peak(sim));
        today = MessageLog.Today(sim.State, sim.State.Now);
        Assert.True(MessageLog.AlertsLine(today) == "2 warnings · 1 raid", MessageLog.AlertsLine(today));
        CampaignSim quiet = TestWorld.NewSim();
        quiet.State.Tell(Blue, "Raid inbound.", MessageKind.Air, MessageLevel.Alert, null, 0);
        Assert.True(MessageLog.AlertsLine(MessageLog.Today(quiet.State, quiet.State.Now)) == null, "no warning: the kinds' names, as before");
    }

    // (S3, view 3) A warning that stopped the run: its sentence under ENEMY WARNING, with its grade and credibility.
    public static void AWarningStopGivesTheEnemyWarningHeadline()
    {
        CampaignSim sim = TestWorld.NewSim();
        FastForward run = FastForward.Start(sim, new FastForwardStops(), FastForwardTarget.Date, sim.State.Now.AddHours(6), 0, out string refused);
        Assert.True(run != null, refused);
        sim.GradedReports.Keep(Peak(sim));
        run.Run(0, null, 2000);
        AwayReport away = AwayReport.Of(sim, run.Record);
        Assert.True(away.StopHeadline == "ENEMY WARNING"
                    && away.Stop == "A warning stopped the fast-forward: enemy forces are massing against our ships in the Sea of Japan, expected within about 12 hours (C3, possibly true).",
                    $"{away.StopHeadline}: {away.Stop}");
    }

    // (S3, view 3, E) The run's reports: the warnings first, then the others, each newest first; IntelShown rows, the rest counted.
    public static void TheAwayReportListsTheRunsReportsWarningsFirst()
    {
        // (The fixture's fog of war is off: on here, as reports come only under it.)
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        sim.GradedReports.Keep(Ordinary(sim, text: "Signals intercept: an earlier report, before the run."));
        FastForward run = FastForward.Start(sim, new FastForwardStops(), FastForwardTarget.Date, sim.State.Now.AddHours(6), 0, out string refused);
        Assert.True(run != null, refused);
        sim.State.Now = sim.State.Now.AddMinutes(1);
        run.Record.Started = sim.State.Now;
        for (int i = 0; i < 6; i++)
            sim.GradedReports.Keep(Ordinary(sim, text: $"Signals intercept: report {i}."));
        sim.GradedReports.Keep(Ordinary(sim, 3, 4, "Agent report: an enemy naval force north of Tsushima."));
        sim.GradedReports.Keep(Landing(sim));
        sim.GradedReports.Keep(Peak(sim));
        run.Run(0, null, 2000);
        AwayReport away = AwayReport.Of(sim, run.Record);
        Assert.True(away.IntelCount == 9 && away.Intel.Count == AwayReport.IntelShown, $"9 in the run, {AwayReport.IntelShown} shown ({away.IntelCount}, {away.Intel.Count})");
        string dtg = sim.State.Now.ToString("dd") ;
        Assert.True(away.Intel[0].Warning && away.Intel[0].Text == "WARNING. Enemy forces massing, Sea of Japan, within about 12 hours." && away.Intel[0].Grade == "C3"
                    && away.Intel[0].Time.Length == 7 && away.Intel[0].Time.EndsWith("Z") && away.Intel[0].Time.StartsWith(dtg), $"the peak first: {away.Intel[0].Time} {away.Intel[0].Text}");
        Assert.True(away.Intel[1].Warning && away.Intel[1].Text == "LANDING WARNING. Sasebo, within about 20 hours.", $"then the landing: {away.Intel[1].Text}");
        Assert.True(away.Intel[2].Text == "An enemy naval force north of Tsushima. Unverified." && away.Intel[2].Band == 2, $"then the newest other, its low grade marked: {away.Intel[2].Text}");
        Assert.True(away.Intel[3].Text == "Report 5." && away.Intel.All(i => !i.Text.Contains("before the run")), $"newest first, none from before the run: {away.Intel[3].Text}");
        Assert.True(away.IntelMore == "And 3 more: all of them are under Intelligence, Reports.", away.IntelMore);
        Assert.True(IntelWarnings.Short(sim.State, Landing(sim, 3)) == "LANDING IMMINENT. Sasebo, within about 6 hours.", IntelWarnings.Short(sim.State, Landing(sim, 3)));
        // (The short rows: "5 ships sailed from ...", "Coast south of ...".)
        Assert.True(IntelWarnings.Short(sim.State, Ordinary(sim)) == "5 ships sailed from Vladivostok, heading SW.", IntelWarnings.Short(sim.State, Ordinary(sim)));
        IntelReport beach = Landing(sim);
        beach.BaseId = null;
        beach.Place = "the coast south of Wakkanai";
        Assert.True(IntelWarnings.Short(sim.State, beach) == "LANDING WARNING. Coast south of Wakkanai, within about 20 hours.", IntelWarnings.Short(sim.State, beach));
    }

    // (S3) Few reports: no "And n more"; the fog of war off: no reports, no block.
    public static void NoIntelBlockWithTheFogOff()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = true);
        FastForward run = FastForward.Start(sim, new FastForwardStops(), FastForwardTarget.Date, sim.State.Now.AddHours(1), 0, out string refused);
        Assert.True(run != null, refused);
        sim.GradedReports.Keep(Ordinary(sim));
        run.Run(0, null, 2000);
        AwayReport away = AwayReport.Of(sim, run.Record);
        Assert.True(away.Intel.Count == 1 && away.IntelMore == null, $"one, nothing more ({away.Intel.Count}, {away.IntelMore})");
        CampaignSim clear = TestWorld.NewSim();
        run = FastForward.Start(clear, new FastForwardStops(), FastForwardTarget.Date, clear.State.Now.AddHours(1), 0, out refused);
        Assert.True(run != null, refused);
        // (A report there all the same: the block reads none.)
        clear.State.IntelReports.Of(Blue).Reports.Add(Ordinary(clear));
        run.Run(0, null, 2000);
        away = AwayReport.Of(clear, run.Record);
        Assert.True(away.Intel.Count == 0 && away.IntelCount == 0, $"fog off: none ({away.Intel.Count})");
    }
}
