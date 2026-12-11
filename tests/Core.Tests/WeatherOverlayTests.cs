using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (Rework C2, the weather panel and map overlay, Windy-like) What the
// overlay and the panel work out with nothing of the game in them: the contour lines (isobars, the zones' edges), the colour ramps and
// scales, the effect zones' thresholds, the hover readout, the timeline (now to +72 h), the storm cards and the forecast cone, and one
// moment's frame (image, isobars, zones, symbols) built from the model, with its cost.
internal static class WeatherOverlayTests
{
    private static readonly DateTime Aug1985 = new DateTime(1985, 8, 15, 6, 0, 0, DateTimeKind.Utc);

    // A field's distance from a centre: the contour at a radius is one closed ring, every point at that radius (to the grid's
    // interpolation), and none at a level the field never reaches.
    public static void ContoursTraceARing()
    {
        int rows = 41, cols = 51;
        var v = new double[rows * cols];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                v[r * cols + c] = Math.Sqrt((r - 20) * (r - 20) + (c - 25) * (c - 25));
        List<Contours.Line> lines = Contours.Trace(v, rows, cols, 12.3);
        Assert.True(lines.Count == 1 && lines[0].Closed, $"one closed ring: {lines.Count} lines, closed {lines.FirstOrDefault()?.Closed}");
        double worst = lines[0].Points.Max(p => Math.Abs(Math.Sqrt((p.Row - 20) * (p.Row - 20) + (p.Col - 25) * (p.Col - 25)) - 12.3));
        Assert.True(worst < 0.1 && lines[0].Points.Count > 60, $"on the radius within {worst:0.000} cells, {lines[0].Points.Count} points");
        Assert.True(Contours.Trace(v, rows, cols, 99).Count == 0, "a level never reached: no line");
    }

    // A slope across the grid: one open line from edge to edge (not cut into the cells' segments); NaN cells are left out (the line breaks
    // round them); a saddle gives two lines, never crossing.
    public static void ContoursJoinAndBreak()
    {
        int rows = 20, cols = 30;
        var v = new double[rows * cols];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                v[r * cols + c] = c + 0.3 * r;
        List<Contours.Line> lines = Contours.Trace(v, rows, cols, 14.5);
        Assert.True(lines.Count == 1 && !lines[0].Closed && lines[0].Points.Count >= rows, $"one open line: {lines.Count}, {lines.FirstOrDefault()?.Points.Count} points");
        Assert.True(lines[0].Points.All(p => Math.Abs(p.Col + 0.3 * p.Row - 14.5) < 1e-9), "on the level everywhere");
        for (int c = 0; c < cols; c++)
            v[10 * cols + c] = double.NaN;
        Assert.True(Contours.Trace(v, rows, cols, 14.5).Count == 2, "a row of NaN breaks it in two");
        var saddle = new double[] { 1, 0, 0, 1 };
        Assert.True(Contours.Trace(new double[] { 1, 0, 0, 1 }, 2, 2, 0.5).Count == 2 && Contours.Trace(saddle, 2, 2, 0.4).Count == 2, "a saddle: two lines");
    }

    public static void IsobarLevelsAreEveryFourHpa()
    {
        List<double> levels = Contours.Levels(997.2, 1013.9, WeatherFrame.IsobarHpa);
        Assert.True(levels.SequenceEqual(new double[] { 1000, 1004, 1008, 1012 }), string.Join(",", levels));
        double[] smooth = Contours.Smooth(new double[] { 0, 0, 0, 0, 9, 0, 0, 0, 0 }, 3, 3, 1);
        Assert.True(Math.Abs(smooth[4] - 1) < 1e-9 && Math.Abs(smooth[0] - 9 / 4.0) < 1e-9, $"a box blur: {smooth[4]}, {smooth[0]}");
        var peak = new double[25 * 25];
        for (int i = 0; i < peak.Length; i++)
            peak[i] = 1010 - 20 * Math.Exp(-(Math.Pow(i / 25 - 12, 2) + Math.Pow(i % 25 - 8, 2)) / 20);
        var found = Contours.Extrema(peak, 25, 25, 4, 1, 2);
        Assert.True(found.Count == 1 && found[0] == (12, 8, false), $"one low found at its centre: {string.Join(" ", found)}");
        // At the frame's own radius and stride (8 and 4 cells), centres off the stride's lattice: each found once,
        // where it is (a low at 37, 51 and a high at 70, 22 on a 100 × 120 field).
        int rows = 100, cols = 120;
        var field = new double[rows * cols];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                field[r * cols + c] = 1012 - 18 * Math.Exp(-((r - 37) * (r - 37) + (c - 51) * (c - 51)) / 60.0) + 14 * Math.Exp(-((r - 70) * (r - 70) + (c - 22) * (c - 22)) / 90.0);
        found = Contours.Extrema(field, rows, cols, 8, 4, 2);
        Assert.True(found.Count == 2 && found.Contains((37, 51, false)) && found.Contains((70, 22, true)), $"off-lattice centres at the production stride: {string.Join(" ", found)}");
        // Douglas-Peucker: a line's straight runs dropped, its corners kept, nothing moved more than the tolerance.
        var bent = Enumerable.Range(0, 41).Select(i => i <= 20 ? new GeoPoint(0, i * 0.1) : new GeoPoint((i - 20) * 0.1, 2)).ToList();
        List<GeoPoint> simple = Contours.Simplify(bent, 0.15);
        Assert.True(simple.Count == 3 && simple[1].Lon == 2 && simple[1].Lat == 0, $"an L kept as its three corners: {simple.Count}");
        Assert.True(Math.Abs(Contours.LengthDeg(bent) - 4) < 1e-9, "its length");
    }

    // (Colour ramps like Windy) Wind blue → teal → green → yellow → orange → red → purple, its turns at the gale (34 kn, orange),
    // sea state 8 (41, red) and typhoon force (64, purple); the sea state's continuous value rounds back to the sea state; rain in blocks;
    // each scale's bar gradient runs left to right within 0..1.
    public static void RampsFollowWindy()
    {
        WeatherScale wind = WeatherRamps.Of(WeatherLayer.Wind);
        Rgba calm = wind.At(0), gale = wind.At(34), red = wind.At(41), typhoon = wind.At(64);
        Assert.True(calm.B > calm.R && gale.R > gale.B && gale.G > 100 && red.R > 200 && red.G < 100 && typhoon.B > typhoon.G && typhoon.R > typhoon.G,
                    $"blue calm {calm}, orange gale {gale}, red at 41 kn {red}, purple typhoon {typhoon}");
        Rgba mid = wind.At(17);
        Assert.True(mid.G > mid.R, $"between the stops, interpolated: {mid}");
        for (double kn = 0; kn < 70; kn += 0.5)
            Assert.True((int)Math.Round(WeatherRamps.SeaStateValue(kn), MidpointRounding.AwayFromZero) == Weather.SeaState(kn) || Weather.SeaState(kn) == 9,
                        $"{kn} kn: sea state {Weather.SeaState(kn)}, value {WeatherRamps.SeaStateValue(kn):0.00}");
        WeatherScale rain = WeatherRamps.Of(WeatherLayer.Rain);
        Assert.True(rain.At(0).A == 0 && rain.At(3).R > rain.At(3).G && rain.At(2).B > rain.At(1).R && rain.At(1.2).Equals(rain.At(1)), "rain: dry clear, thunder magenta, blocks");
        foreach (WeatherLayer layer in WeatherRamps.Layers)
        {
            WeatherScale s = WeatherRamps.Of(layer);
            var g = s.Gradient();
            Assert.True(g.Count >= 2 && g[0].Offset == 0 && Math.Abs(g[g.Count - 1].Offset - 1) < 1e-9 && g.Zip(g.Skip(1), (a, b) => b.Offset >= a.Offset).All(x => x)
                        && g.All(x => x.Colour.A >= 110), $"{layer}: the bar's gradient 0..1, increasing, visible");
            Assert.True(s.Ticks.All(t => s.Offset(t.Value) >= 0 && s.Offset(t.Value) <= 1) && !string.IsNullOrEmpty(s.Name) && !string.IsNullOrEmpty(s.Tip) && s.ShortName?.Length <= 9, $"{layer}: ticks on the bar");
        }
        // (Storm tracking leaves the map clear below gale force.)
        Assert.True(WeatherRamps.Of(WeatherLayer.Storms).At(20).A == 0 && WeatherRamps.Of(WeatherLayer.Storms).At(50).A > 200, "storms: only gale force and over");
    }

    private static WeatherSample Sample(double kn, double from = 45, int cloud = 5, bool rain = false, bool fog = false, bool typhoon = false) => new WeatherSample
    {
        Point = new GeoPoint(33.21, 129.68), WindKnots = kn, WindFromDeg = from, SeaState = Weather.SeaState(Math.Round(kn)), CloudIndex = cloud, Cloud = cloud / 8.0,
        Rain = rain, Fog = fog, Typhoon = typhoon, PressureHpa = 998.4,
    };

    // (Effect zones: decks closed at SS8+ or in a typhoon; patrol craft stay in port at SS7+; ... fog: air search ×0.6) The zones from the
    // samples' thresholds.
    public static void ZonesFollowTheThresholds()
    {
        Assert.True(!WeatherZones.PatrolInPort(Sample(33)) && WeatherZones.PatrolInPort(Sample(34)) && !WeatherZones.DecksClosed(Sample(40)), "sea state 7 at 34 kn: patrol craft in port, decks open");
        Assert.True(WeatherZones.DecksClosed(Sample(41)) && WeatherZones.DecksClosed(Sample(20, typhoon: true)), "sea state 8 or a typhoon: decks closed");
        Assert.True(WeatherZones.FogCutsSearch(Sample(5, fog: true)) && WeatherZones.Effects(Sample(5)) == null, "fog; nothing in a breeze");
        Assert.True(WeatherZones.Effects(Sample(44)) == "Decks closed (sea state 8) · patrol craft stay in port", WeatherZones.Effects(Sample(44)));
        Assert.True(WeatherZones.Effects(Sample(5, fog: true)) == "Fog: air search ×0.6", WeatherZones.Effects(Sample(5, fog: true)));
    }

    // (The readout: "33.2°N 129.7°E · 998 hPa / Broken cloud, rain / Wind NE 22 kn · sea state 5 / Decks closed" and the climate name.)
    public static void TheReadoutReadsAsDesigned()
    {
        var lines = WeatherReadout.Lines(Sample(22, 45, 6, rain: true), "Sea of Japan: summer");
        Assert.True(lines.SequenceEqual(new[] { "33.2°N 129.7°E · 998 hPa", "Broken cloud, rain", "Wind NE 22 kn · sea state 5", "Sea of Japan: summer" }), string.Join(" / ", lines));
        var storm = Sample(70, 120, 7, rain: true, typhoon: true);
        storm.HeavyRain = true;
        storm.StormLabel = "Typhoon Kit";
        storm.StormDistanceNm = 43;
        lines = WeatherReadout.Lines(storm, null);
        Assert.True(lines.SequenceEqual(new[] { "33.2°N 129.7°E · 998 hPa", "Overcast, heavy rain", "Wind SE 70 kn · sea state 9", "Typhoon Kit, its centre 45 nm away",
                                                "Decks closed (typhoon) · patrol craft stay in port" }), string.Join(" / ", lines));
        Assert.True(WeatherReadout.Position(new GeoPoint(-21.3, 202)) == "21.3°S 158.0°W", WeatherReadout.Position(new GeoPoint(-21.3, 202)));
    }

    // (F2: the readout anywhere, land too) Over land: said so, the wind without the sea state, none of the effects at sea
    // (decks, patrol craft, the air search for ships), the storm and the climate kept.
    public static void TheReadoutWorksOverLand()
    {
        var storm = Sample(70, 120, 7, rain: true, typhoon: true);
        storm.StormLabel = "Typhoon Kit";
        storm.StormDistanceNm = 43;
        var lines = WeatherReadout.Lines(storm, "Kyushu: summer", land: true);
        Assert.True(lines.SequenceEqual(new[] { "33.2°N 129.7°E · land · 998 hPa", "Overcast, rain", "Wind SE 70 kn", "Typhoon Kit, its centre 45 nm away", "Kyushu: summer" }),
            string.Join(" / ", lines));
        Assert.True(WeatherReadout.Lines(storm, null).Any(l => l.Contains("sea state")), "at sea the sea state stays");
    }

    // (From now to +72 h at most; when the timeline is not at now it says so clearly ("Forecast +36 h"), and a click on Now returns)
    public static void TheTimelineStopsAtSeventyTwoHours()
    {
        var t = new WeatherTimeline();
        DateTime now = new DateTime(1985, 6, 4, 13, 41, 10, DateTimeKind.Utc);
        Assert.True(t.AtNow && t.Shown(now) == new DateTime(1985, 6, 4, 13, 0, 0, DateTimeKind.Utc) && t.Label(now) == "Now · 4 Jun 13:00Z", t.Label(now));
        Assert.True(t.Set(36) && t.Label(now) == "Forecast +36 h · 6 Jun 01:00Z", t.Label(now));
        Assert.True(t.Set(500) && t.OffsetHours == 72 && !t.Set(80) && t.Set(-5) && t.OffsetHours == 0, "held to 0..72 h");
        Assert.True(WeatherTimeline.Cells(now).Count == 25 && WeatherTimeline.Cells(now).Last().Hours == 72, "a cell every 3 h, now to +72 h");
        t.TogglePlay();
        int steps = 0;
        while (t.Playing && steps < 1000)
        {
            t.Advance(0.1);
            steps++;
        }
        Assert.True(t.OffsetHours == 72 && !t.Playing && Math.Abs(steps * 0.1 - 24 * WeatherTimeline.PlaySeconds) < 0.25, $"plays to +72 h and stops: {steps} frames");
        t.TogglePlay();
        Assert.True(t.Playing && t.OffsetHours == 0, "play at the end starts from now again");
        t.Advance(WeatherTimeline.PlaySeconds * 2.01);
        Assert.True(t.OffsetHours == 6, $"two steps: {t.OffsetHours}");
        t.Now();
        Assert.True(t.AtNow && !t.Playing, "Now returns and stops");
    }

    // The storm cards from the model's own storms (a typhoon season): badge from the category, title, figures, motion; the cone round the
    // forecast track (each forecast point inside it, its edge at the cone's radius).
    public static void StormCardsAndConesFromTheModel()
    {
        Assert.True(StormCard.BadgeOf("Typhoon (category 3)") == "TY3" && StormCard.BadgeOf("Super typhoon (category 5)") == "STY" && StormCard.BadgeOf("Tropical storm") == "TS"
                    && StormCard.BadgeOf("Hurricane (category 2)") == "HU2" && StormCard.BadgeOf("Hurricane-force low") == "HF" && StormCard.BadgeOf("Gale") == "G"
                    && StormCard.BadgeOf("Cyclone (category 1)") == "TC1" && StormCard.BadgeOf("Post-tropical storm") == "PT", "badges");
        var model = new WeatherModel(WeatherTheatre.Pacific, 4);
        var reports = Enumerable.Range(0, 20).SelectMany(d => model.Storms(Aug1985.AddDays(d))).Where(r => r.Kind == StormKind.Tropical && r.Forecast.Count >= 2).ToList();
        Assert.True(reports.Count > 0, "typhoon season: storms with a forecast");
        foreach (StormReport r in reports.Take(10))
        {
            StormCard card = StormCard.Of(r);
            Assert.True(card.Badge == StormCard.BadgeOf(r.Now.Category) && card.Title == (r.Name ?? card.Title) && card.Figures == $"{r.Now.WindKn:0} kn · {r.Now.PressureHpa:0} hPa",
                        $"{r.Now.Label}: {card.Badge} {card.Title} {card.Figures}");
            Assert.True(r.Past.Count == 0 || card.Moving != null, $"{r.Now.Label}: its motion");
            List<GeoPoint> cone = StormCard.ConeOf(r);
            // (A union of circles: each forecast circle inside it, the last one on its edge, every edge point on one of
            // the circles along the track, so it never folds back.)
            foreach (StormPoint f in r.Forecast)
            {
                double edge = cone.Min(p => GeoPoint.DistanceNm(p, f.Point));
                Assert.True(edge >= f.ConeNm - Math.Max(8, 0.05 * f.ConeNm), $"{r.Now.Label} +{(f.Utc - r.Now.Utc).TotalHours:0} h: cone edge {edge:0} nm, radius {f.ConeNm:0}");
            }
            StormPoint last = r.Forecast[r.Forecast.Count - 1];
            Assert.True(Math.Abs(cone.Min(p => GeoPoint.DistanceNm(p, last.Point)) - last.ConeNm) < Math.Max(8, 0.05 * last.ConeNm), $"{r.Now.Label}: the last circle on the edge");
            var along = new List<(GeoPoint, double)>();
            var stops = new[] { (r.Now.Point, WeatherModel.ConeStartNm) }.Concat(r.Forecast.Select(f => (f.Point, f.ConeNm))).ToList();
            for (int k = 0; k + 1 < stops.Count; k++)
                for (int s = 0; s <= 40; s++)
                {
                    double t = s / 40.0;
                    along.Add((new GeoPoint(stops[k].Item1.Lat + (stops[k + 1].Item1.Lat - stops[k].Item1.Lat) * t, stops[k].Item1.Lon + (stops[k + 1].Item1.Lon - stops[k].Item1.Lon) * t),
                               stops[k].Item2 + (stops[k + 1].Item2 - stops[k].Item2) * t));
                }
            double off = cone.Max(p => along.Min(c => Math.Max(0, GeoPoint.DistanceNm(p, c.Item1) - c.Item2)));
            Assert.True(off < 12 && cone.All(p => along.All(c => GeoPoint.DistanceNm(p, c.Item1) > c.Item2 - Math.Max(10, 0.05 * c.Item2))), $"{r.Now.Label}: the edge on the union's boundary ({off:0.0} nm off)");
            string label = StormCard.PointLabel(r.Forecast[0], r.Now.Utc);
            Assert.True(label.StartsWith("+24 h · ") && label.Contains(" kn "), label);
        }
        Assert.True(StormCard.ConeOutline(new[] { (new GeoPoint(20, 130), 50.0) }).All(p => Math.Abs(GeoPoint.DistanceNm(p, new GeoPoint(20, 130)) - 50) < 1.5), "one point: a circle");
        // A sharp recurvature (north, then back south-east): the outline never crosses itself.
        var hairpin = new[] { (new GeoPoint(20, 130), 25.0), (new GeoPoint(23, 130), 80.0), (new GeoPoint(24, 132), 135.0), (new GeoPoint(21, 134), 190.0) };
        List<GeoPoint> folded = StormCard.ConeOutline(hairpin);
        bool Crosses(GeoPoint a, GeoPoint b, GeoPoint c, GeoPoint d)
        {
            double Side(GeoPoint p, GeoPoint q, GeoPoint s) => (q.Lon - p.Lon) * (s.Lat - p.Lat) - (q.Lat - p.Lat) * (s.Lon - p.Lon);
            return Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;
        }
        int n = folded.Count, crossings = 0;
        for (int i = 0; i < n; i++)
            for (int j = i + 2; j < n; j++)
                if (!(i == 0 && j == n - 1) && Crosses(folded[i], folded[(i + 1) % n], folded[j], folded[(j + 1) % n]))
                    crossings++;
        Assert.True(n > 20 && crossings == 0, $"a hairpin's cone: {n} points, {crossings} crossings");
    }

    // One moment's frame over the Pacific in a typhoon season: the image's size and straight pixels, nothing on land for the sea state,
    // isobars on their levels (against the model's own pressure there, smoothed), the zones round the strongest storm, symbols where it rains
    // or there is fog, the wind between the grid's points; and its cost, built off the main thread in the game.
    public static void AFrameIsBuiltFromTheModel()
    {
        // (The real Pacific theatre, East Asia 1985's and Red Tide's: the cost measured at its size.)
        GeoBounds area = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")).bounds;
        var nav = new NavGrid(Heightmap.Load(area, TestPaths.Heightmap), area);
        var model = new WeatherModel(WeatherTheatre.Pacific, 4, area);
        var (w, h) = WeatherFrame.SizeOf(area, 0.25);
        var clock = Stopwatch.StartNew();
        bool[] water = WeatherFrame.WaterOf(area, 0.25, nav.IsWater);
        double maskMs = clock.Elapsed.TotalMilliseconds;
        // (The season's day with the strongest storm.)
        DateTime when = Enumerable.Range(0, 30).Select(d => Aug1985.AddDays(d)).OrderByDescending(t => model.Storms(t).Select(r => r.Now.WindKn).DefaultIfEmpty(0).Max()).First();
        Assert.True(model.Storms(when).Max(r => r.Now.WindKn) >= 64, $"a typhoon on {when:u}");
        var request = new WeatherFrame.Request { Model = model, Area = area, Utc = when, Layer = WeatherLayer.SeaState, Zones = true, Water = water, Width = w, Height = h };
        WeatherFrame frame = WeatherFrame.Build(request);
        Assert.True(frame.Pixels.Length == w * h * 4 && w == 480 && h == 436, $"image {w} × {h}");
        for (int i = 0; i < w * h; i++)
        {
            byte a = frame.Pixels[i * 4 + 3];
            Assert.True(water[i] || a == 0, "the sea state draws nothing on land");
        }
        Assert.True(frame.Isobars.Count > 10 && frame.Isobars.All(i => i.Hpa % 4 == 0 && i.Points.Count >= 2), $"isobars: {frame.Isobars.Count}, {frame.Isobars.Sum(i => i.Points.Count)} points simplified");
        double off = frame.Isobars.SelectMany(i => i.Points.Where((p, k) => k % 7 == 0).Select(p => Math.Abs(model.At(p, when).PressureHpa - i.Hpa))).Average();
        Assert.True(off < 2.5, $"the isobars on their pressure (smoothed): {off:0.00} hPa off on average");
        Assert.True(frame.Centres.Any(c => !c.High) && frame.Centres.Any(c => c.High), $"highs and lows: {frame.Centres.Count}");
        Assert.True(frame.Centres.All(c => frame.Storms.All(s => GeoPoint.DistanceNm(s.Now.Point, c.Point) >= WeatherFrame.CentreStormNm)), "no H or L on a tracked storm");
        StormReport strongest = frame.Storms.OrderByDescending(r => r.Now.WindKn).First();
        Assert.True(frame.DecksEdges.Any(e => e.Any(p => GeoPoint.DistanceNm(p, strongest.Now.Point) < 300)), $"decks closed round {strongest.Now.Label}");
        Assert.True(frame.PatrolEdges.Count > 0 && frame.Symbols.Count > 50 && frame.Symbols.Any(s => s.Coarse) && frame.Symbols.Any(s => !s.Coarse), $"zones and symbols: {frame.Symbols.Count}");
        foreach (var (p, symbol, _) in frame.Symbols.Take(200))
            Assert.True(WeatherFrame.SymbolOf(model.At(p, when)) == symbol, $"{symbol} at {p.Lat:0.0},{p.Lon:0.0}");
        WeatherSample at = frame.Grid.At(100, 100);
        var (u, v, inside) = frame.WindAt(at.Point.Lat, at.Point.Lon);
        Assert.True(inside && Math.Abs(u - at.WindU) < 1e-9 && Math.Abs(v - at.WindV) < 1e-9 && !frame.WindAt(area.latMax + 1, 120).Inside, "the wind between the grid's points");

        // The cost (a new moment each time: the grid is not cached), and the wind layer without zones.
        var times = new List<double>();
        WeatherFrame last = null;
        for (int k = 1; k <= 5; k++)
        {
            request.Utc = when.AddHours(k);
            request.Layer = k % 2 == 0 ? WeatherLayer.Wind : WeatherLayer.Rain;
            last = WeatherFrame.Build(request);
            times.Add(last.BuildMs);
        }
        Console.WriteLine($"    (weather frame 0.5 deg grid + {w}x{h} image: {times.Average():0} ms on average, {times.Max():0} ms at most, last: grid {last.GridMs:0}, image {last.ImageMs:0}, lines {last.LinesMs:0}; water mask once {maskMs:0} ms)");
        Assert.True(times.Average() < 400, $"a frame in {times.Average():0} ms");
    }

    // ((Globe map, package 4) The image's pixels for the globe's drape (straight): the premultiplied colour divided by the alpha
    // before rounding, so a faint area keeps its whole colour (alpha 10 of 255 still gives 204 for 0.8); nothing seen (alpha 0) black.
    // ((Package 5) The flat map's premultiplied form went with the flat map.)
    public static void WeatherStraightPixelsUnpremultiply()
    {
        var p = new byte[4];
        WeatherFrame.Pixel(p, 0, 0.2, 0.1, 0.05, 0.5);
        Assert.True(p[0] == 102 && p[1] == 51 && p[2] == 26 && p[3] == 128, $"straight at half: {p[0]},{p[1]},{p[2]},{p[3]}");
        double a = 10 / 255.0;
        WeatherFrame.Pixel(p, 0, 0.8 * a, 0.4 * a, 0.0, a);
        Assert.True(p[0] == 204 && p[1] == 102 && p[2] == 0 && p[3] == 10, $"a faint pixel keeps its colour: {p[0]},{p[1]},{p[2]},{p[3]}");
        WeatherFrame.Pixel(p, 0, 0, 0, 0, 0);
        Assert.True(p[0] == 0 && p[1] == 0 && p[2] == 0 && p[3] == 0, "alpha 0 stays black");
    }
}
