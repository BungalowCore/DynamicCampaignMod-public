using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework D3) The war will as the screens show it (Sim/WarWillView): the meters and their marks, the day chart from the change log, the
// talks' forecast, the change list fog-safe with weariness as daily rows, the bases by weight and their tooltip line, the top bar's
// tooltip, and Offer terms (WarEnding.AskTerms: its paper to confirm) only when our terms can be offered.
internal static class WarWillViewTests
{
    private static CampaignSim Sim(bool newRules = true)
    {
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { NewRules = newRules }), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextIntelWatch = DateTime.MaxValue;
        return sim;
    }

    // The meters' shares and marks (50 pressure, 25 talks, 0 collapse), and the weariness rate's words with the behind bonus.
    public static void TheMetersAndTheirMarks()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "red", 60);
        WarWill.TestSet(sim.State, "blue", 80);
        // (Drawn 0 to 400.) (1.0.1: 0 to 1000; the fixture's own marks, 50 and 25, unchanged.)
        Assert.True(WarWillView.Share(sim.State, "blue") == 0.08 && WarWillView.Share(sim.State, "red") == 0.06, "shares");
        List<WarWillView.Mark> marks = WarWillView.Marks(sim.State);
        Assert.True(marks.Select(m => $"{m.Value} {m.Label}").SequenceEqual(new[] { "50 pressure", "25 talks", "0 collapse" }), string.Join(", ", marks.Select(m => m.Label)));
        Assert.True(WarWillView.RateText(sim.State, "blue") == "2 a day" && WarWillView.RateText(sim.State, "red") == "3 a day (15+ behind: x1.5)",
                    $"{WarWillView.RateText(sim.State, "blue")} / {WarWillView.RateText(sim.State, "red")}");
        Assert.True(!WarWillView.Shown(Sim(newRules: false).State), "classic: nothing shown");
    }

    // ((F6) The chart hour by hour) Each hour's value at its end, written by the steps (weariness hour by hour, a change
    // in the hour it came), now's last; the last hour's change; drawn in its box, the scale at the top and 0 at the bottom; the marks' levels.
    public static void TheChartFollowsTheHours()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        DateTime start = state.Now;
        WarWill.Update(state);
        for (int h = 1; h <= 50; h++)
        {
            state.Now = start.AddHours(h);
            WarWill.Update(state);
            if (h == 10)
                WarWill.TestShift(state, "blue", -10);
        }
        List<double> blue = WarWillView.Hourly(state, "blue");
        double hour = 2.0 / 24;
        Assert.True(blue.Count == 51, $"hours: {blue.Count}");
        Assert.True(Math.Abs(blue[0] - (100 - hour)) < 1e-6 && Math.Abs(blue[9] - (100 - 10 * hour)) < 1e-6 && Math.Abs(blue[10] - (100 - 10 - 11 * hour)) < 1e-6
                    && Math.Abs(blue[49] - (100 - 10 - 50 * hour)) < 1e-6 && blue[50] == WarWill.Of(state, "blue"),
                    string.Join(", ", blue.Take(12).Select(v => v.ToString("0.00"))));
        Assert.True(Math.Abs(WarWillView.LastHour(state, "blue") + hour) < 1e-6, $"the last hour: {WarWillView.LastHour(state, "blue")}");
        Assert.True(WarWillView.Line(new List<double> { 100, 50, 0 }, 200, 100) == "M 0,0 L 100,50 L 200,100", WarWillView.Line(new List<double> { 100, 50, 0 }, 200, 100));
        Assert.True(WarWillView.Line(new List<double> { 80 }, 200, 100) == "M 0,20 L 200,20", "one value: flat");
        // ((Audit L16) A level stretch's inside points left out (the same line drawn), its ends and every turn kept.)
        string level = WarWillView.Line(new List<double> { 50, 50, 50, 50, 0, 0, 25.04, 25, 25 }, 800, 100);
        Assert.True(level == "M 0,50 L 300,50 L 400,100 L 500,100 L 600,75 L 800,75", level);
        Assert.True(WarWillView.Level(25, 200, 100) == "M 0,75 L 200,75", WarWillView.Level(25, 200, 100));
        // ((F9) A scale above 100: 180 at the top.)
        Assert.True(WarWillView.Line(new List<double> { 180, 90, 0 }, 200, 100, 180) == "M 0,0 L 100,50 L 200,100", WarWillView.Line(new List<double> { 180, 90, 0 }, 200, 100, 180));
        Assert.True(WarWillView.Level(45, 200, 100, 180) == "M 0,75 L 200,75", WarWillView.Level(45, 200, 100, 180));
    }

    // The change list newest first, weariness as daily rows, the enemy's unknown causes unknown; the top bar's tooltip with the last changes.
    public static void TheChangeListIsFogSafe()
    {
        CampaignSim sim = Sim();
        sim.Invasions.Capture(sim.State.Definition.Base("vladivostok"), "blue", new List<GroundUnit>());
        var flight = new Flight { Id = sim.State.NextId(), Name = "Red 1", SideId = "red", UnitIni = "sov_mig-23", Position = new GeoPoint(40, 135) };
        CampaignLogs.AircraftLost(sim.State, sim.Catalog, flight, 30, "Ran out of fuel");
        sim.State.Now = sim.State.Now.AddDays(1).AddHours(1);
        WarWill.Update(sim.State);
        List<WarWillView.Row> rows = WarWillView.Rows(sim.State);
        Assert.True(rows.Count == 4 && rows[0].Cause.StartsWith("War weariness") && rows.Count(r => r.Cause.StartsWith("War weariness")) == 2, string.Join(" | ", rows.Select(r => r.Cause)));
        Assert.True(rows[2].Side == "Enemy" && rows[2].Amount == "-3" && rows[2].Cause == WarWillChange.UnknownCause && rows[3].Cause == "Vladivostok lost" && !rows[3].Ours,
                    string.Join(" | ", rows.Select(r => $"{r.Side} {r.Amount} {r.Cause}")));
        Assert.True(WarWillView.Rows(sim.State, 2).Count == 2, "at most the count");
        string tip = WarWillView.Tip(sim.State);
        Assert.True(tip.StartsWith("War will: ours ") && tip.Contains("War weariness: ours 2 a day") && tip.Contains("Last changes:")
                    && tip.Contains($"enemy -3 ({WarWillChange.UnknownCause})") && !tip.Contains("Ran out of fuel") && !tip.Contains("weariness, "), tip);
    }

    // Where the talks stand: at the rates now ("about N days"), within a day, open with our terms, an offer waiting, the result.
    public static void TheTalksForecast()
    {
        CampaignSim sim = Sim();
        Assert.True(WarWillView.Talks(sim.State) == "Talks in about 38 days at this rate (weariness alone; both about together).", WarWillView.Talks(sim.State));
        WarWill.TestSet(sim.State, "red", 60);
        Assert.True(WarWillView.Talks(sim.State) == "Talks in about 12 days at this rate (weariness alone; the enemy's first).", WarWillView.Talks(sim.State));
        WarWill.TestSet(sim.State, "blue", 26);
        Assert.True(WarWillView.Talks(sim.State) == "Talks within a day at this rate (ours first).", WarWillView.Talks(sim.State));
        WarEnding.TestTalks(sim.State, 40, 25);
        Assert.True(WarWillView.Talks(sim.State).StartsWith("Talks are open: we lead by enough to offer terms"), WarWillView.Talks(sim.State));
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(WarWillView.Talks(sim.State) == "Talks are open: our terms' paper waits for your answer.", WarWillView.Talks(sim.State));
        WarEnding.Accept(sim.State);
        Assert.True(WarWillView.Talks(sim.State).StartsWith("The war is over: marginal victory,"), WarWillView.Talks(sim.State));
    }

    // Offer terms: refused unless talks are open and we lead by 10; then its paper up as a standing offer of ours (confirmed there), no
    // message and the offers' timing kept; once.
    public static void OfferTermsOnlyWhenAvailable()
    {
        CampaignSim sim = Sim();
        Assert.True(WarEnding.AskTerms(sim.State) != null && sim.State.WarWill.Offer == null, "not available");
        WarEnding.TestTalks(sim.State, 40, 25);
        sim.Advance(sim.State.Now.AddMinutes(1));
        WarEnding.FightOn(sim.State);
        DateTime next = sim.State.WarWill.NextOfferAt, last = sim.State.WarWill.LastOfferAt;
        int messages = sim.State.Messages.Count;
        Assert.True(WarEnding.AskTerms(sim.State) == null && sim.State.WarWill.Offer?.Kind == PeaceKind.OurTerms && sim.State.WarWill.Offer.SideId == "blue", "its paper up");
        int id = sim.State.WarWill.Offer.Id;
        Assert.True(WarEnding.AskTerms(sim.State) == null && sim.State.WarWill.Offer.Id == id, "once");
        Assert.True(sim.State.Messages.Count == messages && sim.State.WarWill.NextOfferAt == next && sim.State.WarWill.LastOfferAt == last && !sim.State.Decided, "no message, timing kept");
        Assert.True(WarEnding.Accept(sim.State) == null && WarEnding.TierOf(sim.State, "blue") == WarTier.MarginalVictory, "confirmed: a marginal victory");
        Assert.True(WarEnding.AskTerms(Sim(newRules: false).State) != null, "classic: never");
    }

    // The bases by weight (the fixture's guessed: naval bases major, ports and airfields minor) and their tooltip line; none under the
    // classic rules.
    public static void TheBasesByWeight()
    {
        CampaignSim sim = Sim();
        List<BaseDefinition> major = WarWillView.OfWeight(sim.State, BaseWeight.Major), minor = WarWillView.OfWeight(sim.State, BaseWeight.Minor);
        Assert.True(major.All(b => b.kind == BaseKind.NavalBase) && minor.All(b => b.kind != BaseKind.NavalBase) && major.Count + minor.Count == sim.State.Definition.bases.Count
                    && WarWillView.OfWeight(sim.State, BaseWeight.Key).Count == 0, $"{major.Count} major, {minor.Count} minor");
        Assert.True(major.Select(b => b.name).SequenceEqual(major.Select(b => b.name).OrderBy(n => n, StringComparer.Ordinal)), "by name");
        Assert.True(WarWillView.BaseLine(sim.State, sim.State.Definition.Base("yokosuka")) == "Major base: -6 war will if lost (+3 back if its own side retakes it)",
                    WarWillView.BaseLine(sim.State, sim.State.Definition.Base("yokosuka")));
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var state = new CampaignState { Definition = real, PlayerSideId = "blue", NewRules = true };
        Assert.True(WarWillView.BaseLine(state, real.Base("yokosuka")) == "Key base: -50 war will if lost (+25 back if its own side retakes it)", WarWillView.BaseLine(state, real.Base("yokosuka")));
        Assert.True(WarWillView.BaseLine(Sim(newRules: false).State, sim.State.Definition.Base("yokosuka")) == null, "classic: none");
    }

    // Older changes dropped past the cap: the chart's hours before the first kept change at its value before it.
    // ((F6) Hours not written by the steps, an older save's: from the change list.)
    public static void TheChartAfterOldChangesWereDropped()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        WarWill.TestShift(state, "blue", -10);
        state.Now = state.Now.AddDays(2).AddHours(1);
        WarWill.TestShift(state, "blue", -5);
        state.WarWill.Changes.RemoveAt(0);
        state.WarWill.Dropped = 1;
        List<double> blue = WarWillView.Hourly(state, "blue");
        Assert.True(blue.Count == 50 && blue[0] == 90 && blue[47] == 90 && blue[48] == 85 && blue[49] == 85, string.Join(", ", blue));
        // (The same, written into the state by the first step of a save without them.)
        WarWill.Update(state);
        Assert.True(state.WarWill.Hourly["blue"].Count == 49 && state.WarWill.Hourly["blue"][0] == 90 && state.WarWill.Hourly["blue"][48] == 85,
                    string.Join(", ", state.WarWill.Hourly["blue"]));
    }

    // A war-will pause set between frames (the test menu) is kept for the driver, without stopping a run's steps; one
    // set by a step ends that run. AskTerms over another standing offer withdraws it first, told.
    public static void APauseBetweenFramesIsKept()
    {
        CampaignSim sim = Sim();
        WarWill.TestSet(sim.State, "red", 49);
        Assert.True(sim.State.WarWill.PauseNow, "(pressure: a pause)");
        Assert.True(sim.Run(30 * 60) == 30 && sim.State.WarWill.PauseNow, "kept for the driver; the run's steps not stopped");
        Assert.True(sim.Run(30 * 60) == 30, "nor the next run's");
        WarEnding.TestTalks(sim.State, 25, 25);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.WarWill.Offer?.Kind == PeaceKind.Armistice, "(an armistice standing)");
        WarWill.TestSet(sim.State, "red", 12);
        Assert.True(WarEnding.AskTerms(sim.State) == null && sim.State.WarWill.Offer.Kind == PeaceKind.OurTerms
                    && sim.State.Messages.Any(m => m.Text.StartsWith("The armistice proposed no longer stands")), "the armistice withdrawn, told; our terms' paper up");
    }
}
