using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Rework Q1.4) The Victory window's pure part (Core/Sim/VictoryList): the 24-hour figures and
// their biggest cause fog-safe, the talks' estimate only with a rate, the chart's box and its big events (5 or more, weariness not), a
// weariness day of both sides one line, the bases' holders in a word, the log tabs' filters, nations and orders, the page text, and the
// signature that tells a change from an idle tick.
internal static class VictoryListTests
{
    private static CampaignSim Sim()
    {
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(TestWorld.Campaign, catalog, new StartOptions { NewRules = true }), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static WarWillChange Add(CampaignState state, string side, double amount, WarWillCause kind, string cause, DateTime when, bool known = true, string seenAs = null, string baseId = null)
    {
        var change = new WarWillChange { When = when, SideId = side, Amount = amount, After = WarWill.Of(state, side) + amount, Kind = kind, Cause = cause, Known = known, SeenAs = seenAs, BaseId = baseId };
        state.WarWill.Add(change);
        return change;
    }

    public static void TheLast24HoursAndTheirBiggestCause()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        state.Now = state.Definition.start.AddDays(3);
        Add(state, "blue", -10, WarWillCause.Losses, "old", state.Now.AddHours(-30));
        Add(state, "blue", -2, WarWillCause.Weariness, "War weariness", state.Now.AddHours(-20));
        Add(state, "blue", -6, WarWillCause.BaseLost, "Naha lost", state.Now.AddHours(-3));
        Add(state, "red", -3, WarWillCause.Losses, "Kiev sunk", state.Now.AddHours(-1), known: false);
        double ours = VictoryList.Last24(state, "blue", out int count, out WarWillChange biggest);
        Assert.True(ours == -8 && count == 2 && biggest.Cause == "Naha lost", $"ours: {ours} in {count}, {biggest?.Cause}");
        double theirs = VictoryList.Last24(state, "red", out count, out biggest);
        Assert.True(theirs == -3 && count == 1 && biggest.CauseFor("blue") == WarWillChange.UnknownCause, $"theirs: {theirs}, as we know it: {biggest?.CauseFor("blue")}");
        state.Now = state.Now.AddHours(20);
        Assert.True(VictoryList.Last24(state, "blue", out count, out _) == -6 && count == 1, "the window slides with the clock");
    }

    public static void TheTalksEstimateOnlyWithARate()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        WarWill.TestSet(state, "blue", 80);
        WarWill.TestSet(state, "red", 50);
        double? days = VictoryList.TalksInDays(state, out bool oursFirst);
        // (Red behind by 15 or more: 3 a day; blue 2 a day: red (50 - 25) / 3 first.)
        Assert.True(days is double d && Math.Abs(d - 25.0 / 3) < 1e-6 && !oursFirst, $"{days} days, ours first {oursFirst}");
        WarWillDefinition rules = WarWill.Rules(state);
        double rate = rules.wearinessPerDay;
        rules.wearinessPerDay = 0;
        try
        {
            Assert.True(VictoryList.TalksInDays(state, out _) == null, "no rate: no estimate");
        }
        finally
        {
            rules.wearinessPerDay = rate;
        }
        WarWill.TestSet(state, "red", 20);
        Assert.True(VictoryList.TalksInDays(state, out _) == null, "talks open: none");
    }

    public static void TheChartsBoxAndItsBigEvents()
    {
        string line = VictoryList.LineData(new List<double> { 200, 100 }, 1000, 240, 200);
        Assert.True(line == "M 0,0 M 1000,240 M 0,0 L 1000,120", line);
        Assert.True(VictoryList.LevelData(25, 1000, 240, 200) == "M 0,0 M 1000,240 M 0,210 L 1000,210", VictoryList.LevelData(25, 1000, 240, 200));
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        DateTime start = state.Definition.start;
        state.Now = start.AddHours(100);
        Add(state, "blue", -4.9, WarWillCause.Losses, "small", start.AddHours(10));
        Add(state, "red", -5, WarWillCause.BaseLost, "Cam Ranh lost", start.AddHours(25));
        Add(state, "red", -12, WarWillCause.Weariness, "War weariness", start.AddHours(48));
        Add(state, "blue", 6, WarWillCause.BaseRetaken, "Naha retaken", start.AddHours(75));
        List<VictoryList.Mark> marks = VictoryList.Marks(state, 100, 240, 200);
        Assert.True(marks.Count == 2 && marks[0].Label == "Cam Ranh lost" && !marks[0].Ours && Math.Abs(marks[0].X - 0.25) < 1e-9
                    && marks[1].Label == "Naha retaken" && marks[1].Ours && Math.Abs(marks[1].X - 0.75) < 1e-9, string.Join(", ", marks.Select(m => $"{m.Label} {m.X}")));
        for (int i = 0; i < 12; i++)
            Add(state, "red", -5, WarWillCause.Losses, $"loss {i}", start.AddHours(80 + i));
        marks = VictoryList.Marks(state, 100, 240, 200);
        Assert.True(marks.Count == VictoryList.MostMarks && marks.Last().Label == "loss 11" && marks.First().Label == "loss 4", "the newest 8, oldest first");
        List<(double X, string Text)> days = VictoryList.DayLabels(state, 100);
        Assert.True(days.Count == 5 && days[0].Text == "day 1" && days[4].Text == "day 5" && Math.Abs(days[4].X - 0.96) < 1e-9, string.Join(", ", days.Select(d => $"{d.Text} {d.X}")));
        Assert.True(VictoryList.DayLabels(state, 30 * 24).Count == 10, "a long war: every few days");
    }

    public static void AWearinessDayOfBothIsOneLine()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        DateTime day = state.Definition.start.AddDays(1);
        Add(state, "blue", -15, WarWillCause.BaseLost, "Naha lost", day.AddHours(-2));
        Add(state, "blue", -2, WarWillCause.Weariness, "War weariness, 4 May", day);
        Add(state, "red", -3, WarWillCause.Weariness, "War weariness, 4 May", day);
        Add(state, "red", -4, WarWillCause.Losses, "secret", day.AddHours(1), known: false);
        List<VictoryList.Change> lines = VictoryList.Changes(state);
        Assert.True(lines.Count == 3 && lines[0].Side == 1 && lines[0].Cause == WarWillChange.UnknownCause && lines[1].Side == 2 && lines[1].Amount == "-2 / -3"
                    && lines[2].Side == 0 && lines[2].Cause == "Naha lost", string.Join(" | ", lines.Select(l => $"{l.Side} {l.Amount} {l.Cause}")));
        Assert.True(lines.Select(l => l.Key).Distinct().Count() == 3, "each its own key");
    }

    public static void TheBasesHoldersInAWord()
    {
        CampaignSim sim = Sim();
        CampaignState state = sim.State;
        BaseDefinition ours = state.Definition.bases.First(b => b.side == "blue" && !b.captured), theirs = state.Definition.bases.First(b => b.side == "red" && !b.captured);
        Assert.True(VictoryList.BaseStatus(state, ours) == ("held", 0) && VictoryList.BaseStatus(state, theirs) == ("held by them", 1), "as at the start");
        state.Now = state.Definition.start.AddDays(6.5);
        state.BaseOwner[ours.id] = "red";
        Assert.True(VictoryList.BaseStatus(state, ours) == ("lost", 1), "lost, no change logged");
        Add(state, "blue", -6, WarWillCause.BaseLost, $"{ours.name} lost", state.Now, baseId: ours.id);
        Assert.True(VictoryList.BaseStatus(state, ours) == ("lost day 7", 1), $"{VictoryList.BaseStatus(state, ours)}");
        state.BaseOwner[theirs.id] = "blue";
        Assert.True(VictoryList.BaseStatus(state, theirs) == ("taken by us", 2), "taken");
        Add(state, "red", -6, WarWillCause.BaseLost, $"{theirs.name} lost", state.Now, baseId: theirs.id);
        Assert.True(VictoryList.BaseStatus(state, theirs) == ("taken day 7", 2), $"{VictoryList.BaseStatus(state, theirs)}");
    }

    public static void TheLogsFiltersNationsAndOrders()
    {
        var log = new CampaignLog();
        DateTime t = new DateTime(1985, 5, 4, 12, 0, 0);
        LogEntry E(RecapKind kind, string name, string nation, double hours, string place = "x", string what = "Battle") =>
            new LogEntry { When = t.AddHours(hours), Kind = kind, Name = name, Nation = nation, Place = place, Event = what };
        foreach (LogEntry e in new[] { E(RecapKind.Ship, "Kidd", "US", 5, "b"), E(RecapKind.Submarine, "Dallas", "US", 1, "a"), E(RecapKind.Aircraft, "P-3C", "US", 3, "c"),
                                       E(RecapKind.Ship, "Shirayuki", "Japan", 4, "d"), E(RecapKind.Land, "SAM", null, 2, "e"), E(RecapKind.Aircraft, "PS-1", "Japan", 6, "f") })
            log.Add(log.Losses, e);
        List<LogEntry> all = VictoryList.Sorted(log.Losses, LogKind.All, null, LogSort.When, false);
        Assert.True(all.Select(e => e.Name).SequenceEqual(new[] { "PS-1", "Kidd", "Shirayuki", "P-3C", "SAM", "Dallas" }), "newest first");
        Assert.True(VictoryList.Sorted(log.Losses, LogKind.All, null, LogSort.When, true).First().Name == "Dallas", "the other way");
        Assert.True(VictoryList.Sorted(log.Losses, LogKind.Ships, null, LogSort.Name, false).Select(e => e.Name).SequenceEqual(new[] { "Dallas", "Kidd", "Shirayuki" }), "ships with submarines, A-Z");
        Assert.True(VictoryList.Sorted(log.Losses, LogKind.All, "Japan", LogSort.Where, true).Select(e => e.Name).SequenceEqual(new[] { "PS-1", "Shirayuki" }), "a nation, Z-A by place");
        Assert.True(VictoryList.Sorted(log.Losses, LogKind.Ashore, null, LogSort.When, false).Single().Name == "SAM", "ashore");
        Assert.True(VictoryList.Nations(log.Losses.Select(e => e.Nation)).SequenceEqual(new[] { "US", "Japan" }), "the most lines first");
        Assert.True(VictoryList.Nations(new[] { "US", "US", null }).Count == 0, "one nation: nothing to filter");
        Assert.True(VictoryList.Nations(new[] { "A", "B", "C", "D", "D" }).SequenceEqual(new[] { "D", "A", "B" }), "at most three");
        Assert.True(VictoryList.Units(log.Losses) == (2, 1, 2, 1), "the units by kind");
        log.Honours["S1"] = new UnitHonours { Key = "S1", Kind = RecapKind.Ship, Name = "Bunker Hill", Kills = 4, Battles = 2, Nation = "US" };
        log.Honours["Q1"] = new UnitHonours { Key = "Q1", Kind = RecapKind.Aircraft, Name = "VF-21", Kills = 4, Battles = 5, Nation = "US" };
        log.Honours["S2"] = new UnitHonours { Key = "S2", Kind = RecapKind.Submarine, Name = "Albacore", Kills = 1, Battles = 9, Nation = "Japan" };
        List<(UnitHonours Honours, int Rank)> ranked = VictoryList.Honours(log, LogKind.All, null, LogSort.Rank, false);
        Assert.True(ranked.Select(h => $"{h.Rank} {h.Honours.Name}").SequenceEqual(new[] { "1 VF-21", "2 Bunker Hill", "3 Albacore" }), string.Join(", ", ranked.Select(h => h.Honours.Name)));
        Assert.True(VictoryList.Honours(log, LogKind.All, null, LogSort.Battles, false)[0].Honours.Name == "Albacore"
                    && VictoryList.Honours(log, LogKind.All, null, LogSort.Name, true)[0].Honours.Name == "VF-21", "by battles, by name the other way");
        Assert.True(VictoryList.Honours(log, LogKind.Ships, null, LogSort.Rank, false).Select(h => h.Rank).SequenceEqual(new[] { 1, 2 }), "ranked within the filter");
        // ((Q1.4: every head sorts) Class A-Z, weapons fired most first, NOW afloat first then the first lost.)
        log.Honours["S1"].Class = "Ticonderoga";
        log.Honours["Q1"].Class = "F-14A";
        log.Honours["S2"].Class = "Yuushio";
        log.Honours["S2"].Weapons["Mk 48"] = 12;
        log.Honours["S1"].Weapons["Harpoon"] = 8;
        log.Honours["S1"].LostAt = t.AddDays(2);
        log.Honours["S2"].LostAt = t.AddDays(1);
        string Order(LogSort sort, bool reversed) => string.Join(",", VictoryList.Honours(log, LogKind.All, null, sort, reversed).Select(h => h.Honours.Key));
        Assert.True(Order(LogSort.Class, false) == "Q1,S1,S2" && Order(LogSort.Class, true) == "S2,S1,Q1", Order(LogSort.Class, false));
        Assert.True(Order(LogSort.Weapons, false) == "S2,S1,Q1" && Order(LogSort.Weapons, true) == "Q1,S1,S2", Order(LogSort.Weapons, false));
        Assert.True(Order(LogSort.Now, false) == "Q1,S2,S1" && Order(LogSort.Now, true) == "S1,S2,Q1", Order(LogSort.Now, false));
        Assert.True(VictoryList.PageText(0, 40, 14) == "1-14 of 14" && VictoryList.PageText(1, 40, 112) == "41-80 of 112" && VictoryList.PageText(0, 40, 0) == ""
                    && VictoryList.LastPage(80, 40) == 1 && VictoryList.LastPage(0, 40) == 0, "the page");
    }

    // ((Q1.4) Our losses a battle's result brings about outside it (held, then written after its lines) carry its engagement: the
    // loss log's Report opens that battle's report; one outside a battle none. Each with its unit file and flag.)
    public static void ALossHeldDuringABattleKeepsItsEngagement()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        Squadron home = state.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0);
        Flight Flight() => new Flight
        {
            Id = state.NextId(), Name = "Ripper 1", SideId = "blue", Nation = "US", SquadronId = home.Id, UnitIni = home.Airframes[0].UnitIni,
            Position = state.Position(state.Base(home.BaseId)), SpeedKnots = 400, MaxFuelNm = 1500,
        };
        CampaignLogs.Begin(state, "Battle", 4242);
        CampaignLogs.AircraftLost(state, sim.Catalog, Flight(), 1, "Ran out of fuel");
        CampaignLogs.End(state);
        LogEntry held = state.Log.Losses.Last();
        Assert.True(held.Engagement == 4242 && held.Event == "Battle: ran out of fuel" && held.UnitIni == home.Airframes[0].UnitIni && held.Nation != null,
                    $"held: {held.Engagement}, {held.Event}, {held.UnitIni}, {held.Nation}");
        CampaignLogs.AircraftLost(state, sim.Catalog, Flight(), 1, "Ran out of fuel");
        Assert.True(state.Log.Losses.Last().Engagement == 0 && state.Log.DuringEngagement == 0, "outside a battle: none");
    }

    public static void TheSignatureTellsAChange()
    {
        var signature = new ViewSignature();
        Assert.True(signature.Begin().Add(3).Add(2.04, 10).Changed(), "the first time");
        Assert.True(!signature.Begin().Add(3).Add(2.01, 10).Changed(), "the same as shown: no change");
        Assert.True(signature.Begin().Add(3).Add(2.06, 10).Changed(), "a tenth more");
        Assert.True(signature.Begin().Add(3).Add(2.06, 10).Add(true).Changed(), "an input more");
        signature.Reset();
        Assert.True(signature.Begin().Add(3).Add(2.06, 10).Add(true).Changed(), "reset: built again");
        signature.Begin();
        for (int i = 0; i < 40; i++)
            signature.Add(i);
        Assert.True(signature.Changed(), "grown past its first size");
        signature.Begin();
        for (int i = 0; i < 40; i++)
            signature.Add(i);
        Assert.True(!signature.Changed(), "and the same 40 again: no change");
    }
}
