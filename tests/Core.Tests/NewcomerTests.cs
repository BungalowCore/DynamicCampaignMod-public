using System;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The 0.22 newcomer fixes that live in Core (batch 4): one way of writing times, the opening SITREP read again.
internal static class NewcomerTests
{
    // One human format (Sim/TimeText): "4 Jun 13:00Z", the time alone on today's date, the year where it matters; never
    // a date-time group or "06-04".
    public static void TimesReadOneWay()
    {
        var when = new DateTime(1985, 6, 4, 13, 0, 0, DateTimeKind.Utc);
        Assert.True(TimeText.At(when) == "4 Jun 13:00Z", TimeText.At(when));
        Assert.True(TimeText.At(when, when.AddHours(-5)) == "13:00Z", "today: the time alone");
        Assert.True(TimeText.At(when, when.AddDays(-1)) == "4 Jun 13:00Z", "another day: with its date");
        Assert.True(TimeText.Dated(when) == "4 Jun 1985 13:00Z" && TimeText.Clock(when.AddMinutes(5)) == "13:05Z", TimeText.Dated(when));
    }

    // An Admiralty order's briefing gives its deadline readably (the date-time group only in its header).
    public static void BriefingDeadlinesAreReadable()
    {
        CampaignSim sim = TestWorld.NewSim();
        AdmiraltyOrder order = null;
        for (int hour = 0; hour < 48 && order == null; hour++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddHours(1));
            order = sim.State.AdmiraltyOrders.FirstOrDefault(o => o.SideId == "blue" && o.Status == OrderStatus.Offered && o.OperationId == 0);
        }
        Assert.True(order != null, "an order offered within two days");
        Briefing briefing = OrderBriefing.Of(sim, order);
        string text = briefing.Text();
        Assert.True(text.Contains($"before {TimeText.At(order.OfferLapses)}"), "answer before a readable time");
        Assert.True(System.Text.RegularExpressions.Regex.IsMatch(briefing.DateTimeGroup, @"^\d{6}Z[A-Z]{3}\d{2}$"), $"the header keeps its date-time group ({briefing.DateTimeGroup})");
    }

    // Losing the last depot is an alert of its own (0.22: only the Shipyard and Logistics panels said it); losing one of
    // several is not.
    public static void LastDepotLostIsAnAlert()
    {
        CampaignSim sim = TestWorld.NewSim(c => { foreach (var b in c.bases) b.depot = b.id == "yokosuka" || b.id == "kure"; });
        var depots = sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == "blue").ToList();
        Assert.True(depots.Count >= 2, $"(blue has {depots.Count} depots)");
        bool Told() => sim.State.Messages.Any(m => m.SideId == "blue" && m.Level == MessageLevel.Alert && m.Text.StartsWith("No depot left"));
        foreach (var depot in depots.Take(depots.Count - 1))
            sim.Invasions.Capture(depot, "red", new System.Collections.Generic.List<GroundUnit>());
        Assert.True(!Told(), "one left: no alert");
        sim.Invasions.Capture(depots.Last(), "red", new System.Collections.Generic.List<GroundUnit>());
        Assert.True(Told(), "the last: an alert");
    }

    // The opening SITREP, told into the Messages panel as text, reads back as the same paper (its Read button, the Guide's).
    public static void OpeningSitrepReadsBackFromItsMessage()
    {
        CampaignSim sim = TestWorld.NewSim();
        if (!sim.State.Feed.Any(Story.IsOpening))
            Story.TellOpening(sim.State, sim.Catalog);
        SideMessage told = sim.State.Feed.First(Story.IsOpening);
        Briefing back = Story.OpeningAsTold(sim.State);
        Assert.True(back != null && back.Subject == "SITREP 001 - GENERAL SITUATION" && back.Sections.Count >= 4, "parsed");
        Assert.True(back.Text() == told.Text, "the same paper as told");
        Assert.True(Briefing.Parse("Sasebo is under attack.") == null && !Story.IsOpening(new SideMessage { Kind = MessageKind.Fleet, Text = told.Text }), "nothing else is one");
    }
}
