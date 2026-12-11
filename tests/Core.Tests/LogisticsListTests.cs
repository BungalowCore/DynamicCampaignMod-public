using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// ((Rework Q1.3) The Logistics window's pure part (Core/Sim/LogisticsList): the pips, the fuel and
// weapons shares as Logistics.Level counts them, "short" as the Fleet's bars, the lanes' counts and threats, the tables' orders, the chart's
// projection across the date line and its track paths.
internal static class LogisticsListTests
{
    public static void PipsAndShortAsShown()
    {
        Assert.True(LogisticsList.Pips(0) == 0 && LogisticsList.Pips(9) == 0 && LogisticsList.Pips(10) == 1 && LogisticsList.Pips(48) == 2 && LogisticsList.Pips(50) == 3
                    && LogisticsList.Pips(100) == 5 && LogisticsList.Pips(140) == 5, "20 % a pip, half up, clamped");
        Assert.True(LogisticsList.IsShort(29) && !LogisticsList.IsShort(30) && !LogisticsList.IsShort(-1), "short under 30 % as shown; nothing to hold never");
        Assert.True(LogisticsList.StockShort(2, 10) && !LogisticsList.StockShort(3, 10) && !LogisticsList.StockShort(0, 0), "a stock line short under 30 % of its want");
        Assert.True(LogisticsList.Percent(-1) == -1 && LogisticsList.Percent(0.295) == 30, "percent as the Fleet's; -1 kept");
    }

    public static void SharesCountAsTheLevelDoes()
    {
        var target = new BaseStock { ShipFuelT = 100, JetFuelT = 50 };
        target.Add("AntiShip", 10);
        target.Add("AirToAir", 20);
        var stock = new BaseStock { ShipFuelT = 50, JetFuelT = 100 };
        stock.Add("AntiShip", 5);
        stock.Add("AirToAir", 40);
        Assert.True(Math.Abs(LogisticsList.FuelShare(stock, target) - 0.75) < 1e-9, "fuel: the mean of ship 50 % and aviation 100 % (capped)");
        Assert.True(Math.Abs(LogisticsList.WeaponsShare(stock, target) - 0.75) < 1e-9, "weapons: the mean of each class, capped");
        Assert.True(LogisticsList.FuelShare(stock, new BaseStock()) == -1 && LogisticsList.WeaponsShare(stock, new BaseStock()) == -1, "nothing to hold: -1");
        double level = Logistics.Level(stock, target);
        Assert.True(Math.Abs(level - 0.75) < 1e-9, "the same counting as the base's level");
    }

    public static void TheLanesWordsAndOrders()
    {
        Assert.True(LogisticsList.LanesSub(6, 2, 1) == "6 good · 2 strained · 1 cut", "the LANES box's sub line");
        var causes = new List<LaneCause>
        {
            new LaneCause { Kind = LaneCauseKind.Submarine, Text = "Submarine contact", Points = -30 },
            new LaneCause { Kind = LaneCauseKind.Escort, Text = "Our escorts", Points = 10 },
            new LaneCause { Kind = LaneCauseKind.Submarine, Text = "Submarine contact", Points = -30 },
            new LaneCause { Kind = LaneCauseKind.Airfield, Text = "Enemy airfield", Points = -20 },
        };
        Assert.True(LogisticsList.Threats(causes) == "Submarine contact, Enemy airfield" && LogisticsList.Threats(null) == "—"
                    && LogisticsList.Threats(new[] { causes[1] }) == "—", "the threats: what lowers it, once each");
        int Lanes(LaneSort sort, bool up, (double Q, double S, string N) a, (double Q, double S, string N) b) =>
            LogisticsList.CompareLanes(sort, up, a.Q, a.S, a.N, a.N, b.Q, b.S, b.N, b.N);
        Assert.True(Lanes(LaneSort.Quality, true, (10, 0, "B"), (50, 0, "A")) < 0 && Lanes(LaneSort.Quality, false, (10, 0, "B"), (50, 0, "A")) > 0, "by quality, the worst first");
        Assert.True(Lanes(LaneSort.Quality, true, (50.2, 0, "B"), (49.8, 0, "A")) > 0, "equal as shown: by name");
        Assert.True(Lanes(LaneSort.Strain, true, (50, 1.2, "B"), (50, 0.5, "A")) < 0 && Lanes(LaneSort.Strain, true, (50, double.PositiveInfinity, "B"), (50, 3, "A")) < 0,
                    "by strain, the most first; no tonnage the most");
        Assert.True(Lanes(LaneSort.Name, true, (50, 0, "a"), (10, 0, "B")) < 0, "by name, ignoring case");
        Assert.True(LogisticsList.CompareBases(BaseSort.Fuel, true, 0, 50, -1, 50, null, 1, 50, 100, 50, null) > 0, "nothing to hold after full");
        Assert.True(LogisticsList.CompareBases(BaseSort.Priority, true, 1, 0, 0, 0, SupplyPriority.High, 0, 0, 0, 0, SupplyPriority.Low) < 0
                    && LogisticsList.CompareBases(BaseSort.Priority, true, 0, 0, 0, 0, null, 1, 0, 0, 0, SupplyPriority.Low) > 0, "High first, none last");
        Assert.True(LogisticsList.CompareBases(BaseSort.Base, true, 3, 0, 0, 0, null, 1, 99, 99, 99, null) > 0, "the lanes' order");
    }

    public static void TheChartFitsAcrossTheDateLine()
    {
        // Guam to Pearl Harbor runs across the date line: unwrapped, a short line, not one round the world.
        var line = new List<GeoPoint> { new GeoPoint(13.4, 144.7), new GeoPoint(19, 170), new GeoPoint(20, -175), new GeoPoint(21.3, -157.9) };
        LogisticsList.ChartFrame frame = LogisticsList.Frame(new List<IReadOnlyList<GeoPoint>> { line }, 400, 220, 20);
        Assert.True(frame.Valid, "a frame");
        var mapped = line.Select(frame.Map).ToList();
        Assert.True(mapped.All(p => p.X >= 19.99 && p.X <= 380.01 && p.Y >= 19.99 && p.Y <= 200.01), $"inside the box less its margin: {string.Join(" ", mapped.Select(p => $"{p.X:0},{p.Y:0}"))}");
        for (int i = 1; i < mapped.Count; i++)
            Assert.True(mapped[i].X > mapped[i - 1].X, "west to east in order across the date line");
        Assert.True(mapped[0].Y > mapped[3].Y, "north up: Guam lower than Pearl");
        Assert.True(Math.Abs(LogisticsList.Unwrap(-170, 175) - 190) < 1e-9 && Math.Abs(LogisticsList.Unwrap(170, -175) + 190) < 1e-9, "unwrapped");
        string track = LogisticsList.TrackData(line, frame, 12, 3);
        Assert.True(track.StartsWith("M ") && track.Contains(" L ") && track.Split(" M ").Length > 5 && !track.Contains("NaN") && !track.Contains("∞"), $"the line and its ties: {track.Substring(0, Math.Min(80, track.Length))}");
        Assert.True(LogisticsList.TrackData(line.Take(1).ToList(), frame, 12, 3) == "" && !LogisticsList.Frame(new List<IReadOnlyList<GeoPoint>>(), 400, 220, 20).Valid,
                    "nothing to draw: nothing");
        Assert.True(LogisticsList.CircleData(10, 20, 5) == "M 5,20 A 5,5 0 1 1 15,20 A 5,5 0 1 1 5,20 Z", "a ring");
    }
}
