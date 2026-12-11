using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// A click through a stack of map symbols, the autosave's interval, the lane corridor's shape, the fallen islands.
internal static class MapAndSaveFeedbackTests
{
    public static void AClickOnAStackGoesThroughItAndRound()
    {
        var items = new List<(double X, double Y)> { (100, 100), (103, 100), (100, 104), (300, 300) };
        Assert.True(MapStack.Next(items, 0, 101, 101) == 1, "first to second");
        Assert.True(MapStack.Next(items, 1, 101, 101) == 2, "second to third");
        Assert.True(MapStack.Next(items, 2, 101, 101) == 0, "third back to the first");
    }

    public static void AClickElsewhereOrOnALoneSymbolIsTheGames()
    {
        var items = new List<(double X, double Y)> { (100, 100), (103, 100), (300, 300) };
        Assert.True(MapStack.Next(items, 0, 200, 200) == -1, "a click away from the stack");
        Assert.True(MapStack.Next(items, 2, 300, 300) == -1, "a symbol alone");
        Assert.True(MapStack.Next(items, -1, 100, 100) == -1, "nothing selected");
        // A neighbour 12 px off a stack is its own click, whatever is in reach of it.
        var crowded = new List<(double X, double Y)> { (100, 100), (103, 100), (112, 100) };
        Assert.True(MapStack.Next(crowded, 0, 112, 100) == -1, "the neighbour clicked, not the stack");
        Assert.True(MapStack.Next(crowded, 0, 101, 100) == 1, "the stack clicked");
    }

    public static void TheAutosaveComesEveryPeriodOnce()
    {
        var start = new DateTime(1985, 6, 1, 1, 0, 0);
        DateTime last = default;
        Assert.True(!SaveSlots.NewPeriod(ref last, start, 3), "not at the start");
        Assert.True(!SaveSlots.NewPeriod(ref last, start.AddHours(1), 3), "not within the period");
        Assert.True(SaveSlots.NewPeriod(ref last, start.AddHours(2), 3), "at 03:00");
        Assert.True(!SaveSlots.NewPeriod(ref last, start.AddHours(2.5), 3), "once");
        Assert.True(SaveSlots.NewPeriod(ref last, start.AddHours(11), 3), "a jump gives one");
        Assert.True(!SaveSlots.NewPeriod(ref last, start.AddHours(11.1), 3), "and only one");
        DateTime daily = default;
        Assert.True(!SaveSlots.NewPeriod(ref daily, start, 24) && !SaveSlots.NewPeriod(ref daily, start.AddHours(20), 24), "daily: not within the day");
        Assert.True(SaveSlots.NewPeriod(ref daily, start.AddHours(23), 24), "daily: at midnight");
    }

    // ((Review TACTICAL-12; replaces audit fix H04's skip) A period begun inside the 5 real-minute gap after another save is not lost: it is due,
    // made on the first frame after the gap, once (a second period begun meanwhile makes no second save). Off or skipped: nothing, nothing due.
    public static void AnAutosaveHeldByTheGapIsMadeAfterIt()
    {
        var start = new DateTime(1985, 6, 1, 1, 0, 0);
        DateTime last = default;
        bool due = false;
        (bool Save, bool NewPeriod) Frame(double hours, double sinceSave, bool on = true, bool skip = false) =>
            SaveSlots.Autosave(ref last, ref due, start.AddHours(hours), 24, on, skip, sinceSave, 300);
        Assert.True(Frame(0, 1000) == (false, false), "the session's start: none");
        Assert.True(Frame(23, 1000) == (true, true) && !due, "midnight, the gap long past: saved");
        Assert.True(Frame(47, 60) == (false, true) && due, "the next midnight, a battle's save a minute ago: held, due");
        Assert.True(Frame(47.1, 200) == (false, false) && due, "still inside the gap: no burst");
        Assert.True(Frame(47.2, 300) == (true, false) && !due, "the first frame after the gap: made");
        Assert.True(Frame(47.3, 400) == (false, false), "once");
        Assert.True(Frame(71, 10) == (false, true) && due && Frame(95, 20) == (false, true) && due, "two periods in the gap: one due");
        Assert.True(Frame(95.1, 300).Save && !Frame(95.2, 400).Save, "one save for both");
        Assert.True(Frame(119, 10).NewPeriod && due && !Frame(119.1, 400, on: false).Save && !due, "the option turned off: nothing due");
        Assert.True(Frame(143, 10, skip: true) == (false, true) && !due, "a fast-forward with its autosave: nothing due");
    }

    public static void TheCorridorOutlineStandsItsWidthOffTheLine()
    {
        var line = new List<GeoPoint> { new GeoPoint(30, 179), new GeoPoint(31, 180), new GeoPoint(32, 181), new GeoPoint(32.5, 183) };
        List<GeoPoint> outline = Lanes.CorridorOutline(line);
        Assert.True(outline.Count > line.Count * 2, "both sides and the ends");
        foreach (GeoPoint p in outline)
        {
            double nearest = line.Min(q => GeoPoint.DistanceNm(p, q));
            Assert.True(nearest > Lanes.CorridorNm - 12 && nearest < Lanes.CorridorNm + 1, $"{p.Lat:0.00},{p.Lon:0.00} is {nearest:0.0} nm off the line");
            Assert.True(p.Lon > 170 && p.Lon < 195, $"its longitude stays with the line's over the date line: {p.Lon:0.00}");
        }
    }

    public static void TheFallenIslandsAreRedsWholeAndNoArmyStandsOnThem()
    {
        CampaignState state = LandFrontTests.NewState("east_asia_1985");
        LandFronts land = LandFrontTests.LandOf(state);
        land.Update();
        byte red = (byte)land.SideIndex("red");
        Assert.True(land.Map.Cells.Where(c => c.Country == "Philippines").All(c => land.Owner[c.Index] == red), "the Philippines are all red's");
        // ((The new start) Taiwan red's but for the Republic of China's pocket in its eastern mountains, its own divisions
        // there: blue's cells all east of the island's west coast cities, Taipei, Taichung and Kaohsiung red's.)
        var taiwan = land.Map.Cells.Where(c => c.Country == "Taiwan").ToList();
        var pocket = taiwan.Where(c => land.Owner[c.Index] != red).ToList();
        Console.WriteLine($"    Taiwan: {taiwan.Count} cells, {pocket.Count} blue, west to {(pocket.Count == 0 ? 0 : pocket.Min(c => c.Centre.Lon)):0.00}");
        Assert.True(pocket.Count > 0 && pocket.Count < taiwan.Count / 2 && pocket.All(c => c.Centre.Lon > 120.7), $"Taiwan's blue pocket in the east ({pocket.Count} cells)");
        foreach (var (city, lat, lon) in new[] { ("Taipei", 25.03, 121.56), ("Taichung", 24.15, 120.67), ("Kaohsiung", 22.63, 120.30) })
            Assert.True(land.Owner[(land.Map.CellAt(lat, lon) ?? land.Map.NearestCell(lat, lon, 15)).Index] == red, $"{city} red's");
        Assert.True(state.Fronts.Divisions.Any(d => d.SideId == "blue" && pocket.Any(c => c.Id == d.CellId)), "the Republic of China's divisions in the pocket");
        Assert.True(land.CellsOf("okinawa").All(c => land.Owner[c.Index] == red), "Okinawa is all red's");
        var redCells = new HashSet<string>(land.Map.Cells.Where(c => land.Owner[c.Index] == red).Select(c => c.Id));
        Assert.True(!state.Fronts.Divisions.Any(d => d.SideId == "blue" && redCells.Contains(d.CellId)), "no blue division on red ground");
    }
}
