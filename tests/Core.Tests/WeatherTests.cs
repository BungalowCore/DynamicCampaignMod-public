using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework C1, the weather model) A moving weather field held to a
// climatology per theatre, with tracked storms, seeded per game, the same at a point, on the overlay's grid and in a forecast; the
// battles take their weather from it. These tests measure it: determinism, smoothness, drift, the seasons against the tables, the
// typhoon seasons and tracks, the Atlantic's gales, the per-game seed, the battles, speed; and what it changes against the old
// per-square draw (WeatherLegacy).
internal static class WeatherTests
{
    private static readonly DateTime Aug1985 = new DateTime(1985, 8, 15, 0, 0, 0, DateTimeKind.Utc);
    private static readonly GeoPoint Okhotsk = new GeoPoint(50, 148), SouthChinaSea = new GeoPoint(15, 115), SeaOfJapan = new GeoPoint(40, 134);

    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Def(string id)
    {
        lock (Definitions)
        {
            if (!Definitions.TryGetValue(id, out CampaignDefinition d))
                Definitions[id] = d = CampaignDefinition.Load(TestPaths.Campaign(id));
            return d;
        }
    }

    // Every 6 hours of a month at a place, over a few games (seeds).
    private static List<WeatherSample> Month(WeatherTheatre theatre, GeoPoint p, int month, int year = 1985, int seeds = 6)
    {
        var list = new List<WeatherSample>();
        for (int seed = 1; seed <= seeds; seed++)
        {
            var model = new WeatherModel(theatre, seed);
            var start = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
            for (int h = 0; h < DateTime.DaysInMonth(year, month) * 24; h += 6)
                list.Add(model.At(p, start.AddHours(h)));
        }
        return list;
    }

    private static double Share(List<WeatherSample> list, Func<WeatherSample, bool> test) => list.Count(test) / (double)list.Count;

    private static bool From(WeatherSample s, params string[] points) => points.Contains(WeatherSample.PointOf(s.WindFromDeg));

    private static double Vector(WeatherSample a, WeatherSample b) => Math.Sqrt(Math.Pow(a.WindU - b.WindU, 2) + Math.Pow(a.WindV - b.WindV, 2));

    // ---------------------------------------------------------------------------------------------------------------------------------

    // (Deterministic: the battle at a point, the overlay sampling a grid and a 5-day forecast all agree) Two models of the
    // same seed (no shared cache) give the same weather; the grid's samples are At's at those points; the storms' forecast points are
    // where Storms puts them when that day comes, and At finds the storm there.
    public static void TheSameSeedAndTimeGiveTheSameWeather()
    {
        WeatherModel a = new WeatherModel(WeatherTheatre.Pacific, 42), b = new WeatherModel(WeatherTheatre.Pacific, 42);
        var rng = new Random(5);
        for (int i = 0; i < 300; i++)
        {
            var p = new GeoPoint(-45 + rng.NextDouble() * 105, 92 + rng.NextDouble() * 115);
            DateTime t = Aug1985.AddHours(rng.Next(0, 24 * 60));
            WeatherSample x = a.At(p, t), y = b.At(p, t);
            Assert.True(x.WindU == y.WindU && x.WindV == y.WindV && x.PressureHpa == y.PressureHpa && x.CloudIndex == y.CloudIndex && x.Rain == y.Rain && x.Fog == y.Fog
                        && x.Typhoon == y.Typhoon && a.Battle(p, t).Describe() == b.Battle(p, t).Describe(), $"same seed, same weather at {p.Lat:0.0},{p.Lon:0.0} {t:u}");
        }
        DateTime at = Aug1985.AddHours(7);
        WeatherGrid grid = a.Grid(new GeoBounds { latMin = 10, latMax = 40, lonMin = 115, lonMax = 160 }, 0.5, at);
        for (int r = 0; r < grid.Rows; r += 7)
            for (int c = 0; c < grid.Cols; c += 11)
            {
                WeatherSample g = grid.At(r, c), p = b.At(new GeoPoint(grid.LatMin + r * grid.StepDeg, grid.LonMin + c * grid.StepDeg), at);
                Assert.True(g.WindU == p.WindU && g.PressureHpa == p.PressureHpa && g.Rain == p.Rain && g.Fog == p.Fog && g.StormId == p.StormId,
                            $"grid = point at row {r} col {c}");
            }
        // Across the date line in -180..180 terms (the game's): a grid from 175 E to 150 W given as 175..210 or as
        // -185..-150 is the same weather, and At agrees whichever way the longitude is written.
        WeatherGrid continuous = a.Grid(new GeoBounds { latMin = 15, latMax = 25, lonMin = 175, lonMax = 210 }, 1, at);
        WeatherGrid signed = a.Grid(new GeoBounds { latMin = 15, latMax = 25, lonMin = -185, lonMax = -150 }, 1, at);
        for (int r = 0; r < continuous.Rows; r++)
            for (int c = 0; c < continuous.Cols; c++)
            {
                WeatherSample x = continuous.At(r, c), y = signed.At(r, c);
                double lon = signed.LonMin + c;
                WeatherSample p = b.At(new GeoPoint(15 + r, GeoPoint.Lon180(lon)), at), q = b.At(new GeoPoint(15 + r, lon + 360), at);
                Assert.True(x.WindU == y.WindU && x.PressureHpa == y.PressureHpa && y.WindU == p.WindU && p.WindU == q.WindU && p.PressureHpa == q.PressureHpa && y.Rain == p.Rain,
                            $"across the date line at {15 + r} N, {lon} E: grid {x.WindKnots:0.0}/{y.WindKnots:0.0} kn, point {p.WindKnots:0.0}/{q.WindKnots:0.0} kn");
            }
        // The forecast: a typhoon season's storms, each forecast day against that day's own report.
        int checkedDays = 0;
        foreach (StormReport storm in new[] { 1, 6, 11, 16, 21 }.SelectMany(d => a.Storms(new DateTime(1985, 9, d, 0, 0, 0, DateTimeKind.Utc))).Where(s => s.Kind == StormKind.Tropical))
            foreach (StormPoint f in storm.Forecast)
            {
                StormReport then = b.Storms(f.Utc).FirstOrDefault(s => s.Id == storm.Id);
                Assert.True(then != null && GeoPoint.DistanceNm(then.Now.Point, f.Point) < 0.01 && then.Now.WindKn == f.WindKn,
                            $"{storm.Id}: the forecast for {f.Utc:u} is where the storm is then");
                checkedDays++;
            }
        Assert.True(checkedDays >= 3, $"forecast days checked: {checkedDays}");
    }

    // (Spatially and temporally coherent, quantified) Neighbouring points (0.5 degrees, ~30 nm) and hours differ little next to
    // places far apart and days apart: the mean change of the wind vector and of the pressure, over a season of samples.
    public static void TheWeatherIsSmoothInSpaceAndTime()
    {
        var model = new WeatherModel(WeatherTheatre.Atlantic, 3);
        var rng = new Random(11);
        double near = 0, far = 0, hour = 0, days = 0, pNear = 0, pHour = 0, maxHour = 0;
        int n = 600;
        for (int i = 0; i < n; i++)
        {
            var p = new GeoPoint(35 + rng.NextDouble() * 35, -60 + rng.NextDouble() * 70);
            DateTime t = new DateTime(1972, 10, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(rng.Next(0, 24 * 60) + rng.NextDouble());
            WeatherSample s = model.At(p, t);
            WeatherSample east = model.At(new GeoPoint(p.Lat, p.Lon + 0.5), t), away = model.At(new GeoPoint(p.Lat, p.Lon + 20), t);
            WeatherSample next = model.At(p, t.AddHours(1)), later = model.At(p, t.AddDays(3));
            near += Vector(s, east);
            far += Vector(s, away);
            hour += Vector(s, next);
            days += Vector(s, later);
            maxHour = Math.Max(maxHour, Vector(s, next));
            pNear += Math.Abs(s.PressureHpa - east.PressureHpa);
            pHour += Math.Abs(s.PressureHpa - next.PressureHpa);
        }
        near /= n; far /= n; hour /= n; days /= n; pNear /= n; pHour /= n;
        Console.WriteLine($"    wind change: 0.5 deg {near:0.0} kn, 20 deg {far:0.0} kn; 1 h {hour:0.0} kn (max {maxHour:0.0}), 3 days {days:0.0} kn; pressure 0.5 deg {pNear:0.0} hPa, 1 h {pHour:0.00} hPa");
        Assert.True(near < 2.5 && near < far / 6, $"neighbouring points: {near:0.0} kn against {far:0.0} kn far apart");
        Assert.True(hour < 2.5 && hour < days / 6, $"the next hour: {hour:0.0} kn against {days:0.0} kn three days on");
        Assert.True(maxHour < 15, $"no jump from one hour to the next: at most {maxHour:0.0} kn");
        Assert.True(pNear < 1.0 && pHour < 1.0, $"pressure: {pNear:0.00} hPa a half degree, {pHour:0.00} hPa an hour");
    }

    // The noise on its own drifts at WeatherNoise.Drift of the steering: in the July trades at 12 N (9 kn from the east) about 1.3
    // degrees west in 12 h.
    public static void TheNoiseDriftsWithTheTrades()
    {
        var m = new WeatherModel(WeatherTheatre.Pacific, 9);
        var (su, sv) = m.Steering(12, WeatherModel.MonthCoordinate(new DateTime(1985, 7, 1)));
        var scores = new Dictionary<double, double>();
        for (int k = 0; k < 40; k++)
        {
            double h = 136000 + 37 * k;
            double[] now = Enumerable.Range(0, 240).Select(i => WeatherNoise.Flow(WeatherNoise.RowOf(5, 12, h, su, sv), 160 + i * 0.25, 150).C).ToArray();
            double[] then = Enumerable.Range(0, 240).Select(i => WeatherNoise.Flow(WeatherNoise.RowOf(5, 12, h + 12, su, sv), 160 + i * 0.25, 150).C).ToArray();
            for (int shift = -32; shift <= 32; shift++)
            {
                double sum = 0;
                for (int i = 40; i < 200; i++) sum -= Math.Abs(then[i] - now[i - shift]);
                scores[shift * 0.25] = (scores.TryGetValue(shift * 0.25, out double s) ? s : 0) + sum;
            }
        }
        double best = scores.OrderByDescending(e => e.Value).First().Key;
        Assert.True(su < -8 && best <= -0.75 && best >= -2, $"the noise drifts west with the trades ({su:0.0} kn): {best:0.00} degrees in 12 h");
    }

    // (Drifts with the prevailing winds) The whole pattern moves east in the westerlies and west in the trades: the pressure
    // anomaly 12 hours on matches the anomaly shifted downwind better than upwind.

    public static void TheFieldDriftsWithTheSteeringWinds()
    {
        double Lag(WeatherTheatre theatre, double lat, double lon0, DateTime start)
        {
            // The best lag (degrees east, to a quarter degree) between a 60-degree strip now and 12 h on, by the mean absolute
            // difference of the pressure, over three games and sixteen times each (eight times of one game left
            // the trades' answer at the test's threshold).
            var scores = new Dictionary<double, double>();
            foreach (int seed in new[] { 9, 10, 11 })
            {
                var model = new WeatherModel(theatre, seed);
                for (int k = 0; k < 16; k++)
                {
                    DateTime t = start.AddHours(37 * k);
                    // (The anomaly from the climate's mean pressure: the mean's own gradient along the strip would favour no shift.)
                    var climate = new ClimateField(theatre, t);
                    double Anomaly(int i, DateTime when) => model.At(new GeoPoint(lat, lon0 + i * 0.25), when).PressureHpa - climate.At(lat, lon0 + i * 0.25).Slp;
                    double[] now = Enumerable.Range(0, 240).Select(i => Anomaly(i, t)).ToArray();
                    double[] then = Enumerable.Range(0, 240).Select(i => Anomaly(i, t.AddHours(12))).ToArray();
                    for (int shift = -32; shift <= 32; shift++)
                    {
                        double sum = 0;
                        for (int i = 40; i < 200; i++)
                            sum -= Math.Abs(then[i] - now[i - shift]);
                        scores[shift * 0.25] = (scores.TryGetValue(shift * 0.25, out double s) ? s : 0) + sum / 160;
                    }
                }
            }
            return scores.OrderByDescending(e => e.Value).First().Key;
        }
        double westerlies = Lag(WeatherTheatre.Atlantic, 52, -60, new DateTime(1972, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        double trades = Lag(WeatherTheatre.Pacific, 12, 160, new DateTime(1985, 7, 1, 0, 0, 0, DateTimeKind.Utc));
        Console.WriteLine($"    12 h drift: North Atlantic {westerlies:+0.0;-0.0} deg, Pacific trades {trades:+0.0;-0.0} deg");
        Assert.True(westerlies >= 1.5, $"the westerlies carry the weather east: {westerlies:0.0} degrees in 12 h");
        Assert.True(trades <= -0.5, $"the trades carry it west: {trades:0.0} degrees in 12 h");
    }

    // ---------------------------------------------------------------------------------------------------------------------------------

    // The Pacific's seasons (rework C): the NE winter monsoon and the SW summer monsoon in the South China Sea, the winter
    // monsoon and snow on the Sea of Japan, Okhotsk summer fog, Yellow Sea spring fog, the Meiyu/Baiu rains, the southern trades and the
    // Roaring Forties, the central Pacific trades; and the battle-facing rules: thunder under overcast, the sea state from the wind,
    // cloud covers the game knows.
    public static void ThePacificSeasonsFollowTheClimatology()
    {
        var pac = WeatherTheatre.Pacific;
        double ne = Share(Month(pac, SouthChinaSea, 1), s => From(s, "N", "NE", "E"));
        double sw = Share(Month(pac, SouthChinaSea, 8), s => From(s, "S", "SW", "W"));
        List<WeatherSample> japanJan = Month(pac, SeaOfJapan, 1);
        double northerly = Share(japanJan, s => From(s, "N", "NE", "NW"));
        double snow = Share(japanJan, s => s.Snow);
        double fogOkhotsk = Share(Month(pac, Okhotsk, 7), s => s.Fog), fogOkhotskJan = Share(Month(pac, Okhotsk, 1), s => s.Fog);
        double fogYellow = Share(Month(pac, new GeoPoint(36, 123), 4), s => s.Fog);
        double meiyu = Share(Month(pac, new GeoPoint(30, 127), 6), s => s.Precipitation), ecsNov = Share(Month(pac, new GeoPoint(30, 127), 11), s => s.Precipitation);
        List<WeatherSample> coralJul = Month(pac, new GeoPoint(-15, 155), 7);
        double trades = Share(coralJul, s => From(s, "E", "SE", "S"));
        double forties = Share(Month(pac, new GeoPoint(-44, 160), 6), s => From(s, "W", "SW", "NW"));
        double hawaii = Share(Month(pac, new GeoPoint(22, 200), 1), s => From(s, "N", "NE", "E"));
        Console.WriteLine($"    SCS NE monsoon Jan {ne:P0}, SW Aug {sw:P0}; Sea of Japan Jan northerly {northerly:P0}, snow {snow:P0}; Okhotsk fog Jul {fogOkhotsk:P0} / Jan {fogOkhotskJan:P0}; "
                          + $"Yellow Sea fog Apr {fogYellow:P0}; Meiyu Jun rain {meiyu:P0} / Nov {ecsNov:P0}; Coral Sea Jul SE trades {trades:P0}; Forties westerlies {forties:P0}; Hawaii trades {hawaii:P0}");
        Assert.True(ne > 0.6 && sw > 0.5, $"the monsoons: NE {ne:P0} in January, SW {sw:P0} in August");
        Assert.True(northerly > 0.6 && snow > 0.1, $"the Sea of Japan in January: northerly {northerly:P0}, snow {snow:P0}");
        Assert.True(fogOkhotsk > 0.2 && fogOkhotskJan < 0.05, $"Okhotsk fog: {fogOkhotsk:P0} in July, {fogOkhotskJan:P0} in January");
        Assert.True(fogYellow > 0.1, $"Yellow Sea spring fog: {fogYellow:P0}");
        Assert.True(meiyu > 0.3 && meiyu > 1.5 * ecsNov, $"the Meiyu: {meiyu:P0} in June against {ecsNov:P0} in November");
        Assert.True(trades > 0.6 && coralJul.All(s => !s.Typhoon && !s.Snow), $"Coral Sea in July: SE trades {trades:P0}, no cyclone, no snow");
        Assert.True(forties > 0.55 && hawaii > 0.6, $"Roaring Forties westerlies {forties:P0}, Hawaii trades {hawaii:P0}");
        var all = new[] { Okhotsk, SouthChinaSea, SeaOfJapan }.SelectMany(p => new[] { 1, 4, 7, 10 }.SelectMany(m => Month(pac, p, m, seeds: 2))).ToList();
        Assert.True(all.Where(w => w.Thunderstorm).All(w => w.Clouds == "Overcast"), "thunderstorms under overcast");
        Assert.True(all.All(w => w.ToBattle().SeaState == Weather.SeaState(w.ToBattle().WindKnots)), "sea state from the wind");
        Assert.True(all.All(w => BattleWeather.CloudCovers.Contains(w.Clouds)) && all.All(w => !(w.Fog && w.Precipitation)), "cloud covers the game knows; no fog in rain");
    }

    // The long-run chances stay near the tables (rework C1: "held to the climatology by month and place"): rain and fog over a month,
    // the model against its own climate row, within a margin (the moving systems shift the rain a little where storms track).
    public static void TheLongRunChancesStayNearTheTables()
    {
        var places = new (WeatherTheatre Theatre, GeoPoint Point, int Month)[]
        {
            (WeatherTheatre.Pacific, SouthChinaSea, 8), (WeatherTheatre.Pacific, new GeoPoint(30, 127), 6), (WeatherTheatre.Pacific, new GeoPoint(45, 170), 1),
            (WeatherTheatre.Pacific, new GeoPoint(-15, 155), 2), (WeatherTheatre.Atlantic, new GeoPoint(62, -15), 1), (WeatherTheatre.Atlantic, new GeoPoint(56, 3), 10),
            (WeatherTheatre.Atlantic, new GeoPoint(45, -50), 7), (WeatherTheatre.Atlantic, new GeoPoint(73, 35), 7),
        };
        foreach (var (theatre, p, month) in places)
        {
            List<WeatherSample> list = Month(theatre, p, month, theatre == WeatherTheatre.Atlantic ? 1972 : 1985, 8);
            ClimateRow c = new ClimateField(theatre, new DateTime(1985, month, 15)).At(p.Lat, p.Lon);
            double rain = Share(list, s => s.Precipitation), fog = Share(list, s => s.Fog);
            Console.WriteLine($"    {theatre.Id} {p.Lat:0},{p.Lon:0} month {month}: rain {rain:P0} (table {c.Rain:P0}), fog {fog:P0} (table {c.Fog:P0})");
            Assert.True(Math.Abs(rain - c.Rain) < 0.12, $"{p.Lat:0},{p.Lon:0} month {month}: rain {rain:P0} against {c.Rain:P0}");
            Assert.True(fog <= c.Fog + 0.05 && fog >= c.Fog * 0.5 - 0.02, $"{p.Lat:0},{p.Lon:0} month {month}: fog {fog:P0} against {c.Fog:P0}");
        }
    }

    // (Typhoons Jul-Oct at 10-35 N with recurving tracks, a lifetime of 3-7 days, intensifying and decaying) Over twenty games: about 25 a season
    // in the western Pacific (the climatology's ~26), most July-October, hardly any January-March, born 5-22 N in the Philippine and
    // South China Seas, six in ten reaching typhoon strength; each lives 3-7 days, strengthens to its peak and weakens; they run WNW
    // first, and those that reach 28 N turn north-east. The southern cyclones come November to April.
    public static void TyphoonsFormInTheirSeasonAndRecurve()
    {
        var seasons = Enumerable.Range(1, 20).Select(seed => new WeatherModel(WeatherTheatre.Pacific, seed).TropicalSeason("wpac", 1985)).ToList();
        List<WeatherSystem> all = seasons.SelectMany(s => s).ToList();
        double perSeason = all.Count / 20.0, summer = all.Count(s => s.Born.Month >= 7 && s.Born.Month <= 10) / (double)all.Count;
        double winter = all.Count(s => s.Born.Month <= 3) / (double)all.Count, typhoons = all.Count(s => s.Track.Max(p => p.Vmax) >= 64) / (double)all.Count;
        Assert.True(perSeason >= 20 && perSeason <= 32, $"{perSeason:0.0} a season");
        Assert.True(summer > 0.6 && winter < 0.05, $"July-October {summer:P0}, January-March {winter:P0}");
        Assert.True(all.All(s => s.Track[0].Lat >= 5 && s.Track[0].Lat <= 22 && s.Track[0].Lon >= 110 && s.Track[0].Lon <= 165), "born 5-22 N, 110-165 E");
        Assert.True(typhoons > 0.4 && typhoons < 0.75, $"typhoon strength: {typhoons:P0}");
        Assert.True(all.All(s => s.LifeHours >= 72 && s.LifeHours <= 168), "lives 3-7 days");
        // Each fades in and out (no storm appears or vanishes at full strength); nearly all grow to a peak inside their life (a few
        // depressions born off Vietnam run ashore at once and only weaken).
        Assert.True(all.All(s => s.Track[0].Env == 0 && s.Track[s.Track.Length - 1].Env == 0), "faded in and out");
        double grow = all.Count(s => Array.IndexOf(s.Track, s.Track.OrderByDescending(p => p.Vmax).First()) is int peakAt && peakAt > 0 && peakAt < s.Track.Length - 1) / (double)all.Count;
        Assert.True(grow > 0.9, $"grow to a peak and weaken: {grow:P0}");
        double Heading(TrackPoint a, TrackPoint b) => GeoPoint.BearingDeg(new GeoPoint(a.Lat, a.Lon), new GeoPoint(b.Lat, b.Lon));
        List<WeatherSystem> deepTropics = all.Where(s => s.Track[0].Lat < 18 && s.Track.Length > 8).ToList();
        double westward = deepTropics.Count(s => Heading(s.Track[0], s.Track[4]) is double h && h > 250 && h < 340) / (double)deepTropics.Count;
        List<WeatherSystem> north = all.Where(s => s.Track.Any(p => p.Lat > 28)).ToList();
        double recurved = north.Count(s =>
        {
            int i = Array.FindIndex(s.Track, p => p.Lat > 28);
            return i + 2 < s.Track.Length && Heading(s.Track[i], s.Track[i + 2]) is double h && (h < 90 || h > 350);
        }) / (double)north.Count(s => Array.FindIndex(s.Track, p => p.Lat > 28) + 2 < s.Track.Length);
        Console.WriteLine($"    WPAC: {perSeason:0.0} a season, Jul-Oct {summer:P0}, typhoons {typhoons:P0}; WNW in the first day {westward:P0}; north of 28 N heading N-NE {recurved:P0} ({north.Count} storms)");
        Assert.True(westward > 0.7, $"WNW first: {westward:P0}");
        Assert.True(recurved > 0.7, $"recurving north-east beyond 28 N: {recurved:P0}");
        List<WeatherSystem> south = Enumerable.Range(1, 20).SelectMany(seed => new WeatherModel(WeatherTheatre.Pacific, seed).TropicalSeason("south", 1985)).ToList();
        double southSeason = south.Count(s => s.Born.Month >= 11 || s.Born.Month <= 4) / (double)south.Count;
        Assert.True(southSeason > 0.9 && south.All(s => s.Track[0].Lat < 0), $"southern cyclones in November-April: {southSeason:P0}");
        // A typhoon passing is a battle's typhoon: somewhere in its core the weather is Typhoon, sea state 8+, its name in the briefing.
        var model = new WeatherModel(WeatherTheatre.Pacific, 1);
        WeatherSystem strong = model.TropicalSeason("wpac", 1985).First(s => s.Track.Max(p => p.Vmax) >= 90);
        int top = Array.IndexOf(strong.Track, strong.Track.OrderByDescending(p => p.Vmax).First());
        DateTime when = strong.Born.AddHours(top * WeatherModel.StepHours);
        TrackPoint eye = strong.At(when);
        BattleWeather inIt = model.Battle(GeoPoint.Offset(new GeoPoint(eye.Lat, eye.Lon), 90, eye.R * 1.2), when);
        Assert.True(inIt.Typhoon && inIt.SeaState >= 8 && inIt.Rain && inIt.Clouds == "Overcast" && inIt.Describe().Contains("yphoon " + strong.Name + ":"),
                    $"in {strong.Name}'s core: {inIt.Describe()}");
        Assert.True(!model.Battle(GeoPoint.Offset(new GeoPoint(eye.Lat, eye.Lon), 90, 900), when).Typhoon, "900 nm off: no typhoon");
    }

    // (Storms move and live 3-7 days) The tracked storms of a season's day: a past track every 6 h from birth, a forecast every
    // day while they live, the cone widening; a storm moves (100 nm a day or more, on average); gale lows live 3-7 days too.
    public static void StormsMoveAndLiveThreeToSevenDays()
    {
        var model = new WeatherModel(WeatherTheatre.Pacific, 4);
        var reports = Enumerable.Range(0, 30).SelectMany(d => model.Storms(new DateTime(1985, 8, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(d))).ToList();
        Assert.True(reports.Any(r => r.Kind == StormKind.Tropical), "typhoon season: tropical storms reported");
        foreach (StormReport r in reports)
        {
            double days = (r.Dies - r.Born).TotalDays;
            Assert.True(days >= 3 - 1e-9 && days <= 7 + 1e-9, $"{r.Now.Label}: lives {days:0.0} days");
            Assert.True(r.Past.Count == 0 || r.Past[0].Utc == r.Born, $"{r.Now.Label}: the track starts at its birth");
            // (The forecast reaches 72 h at most: +24, +48, +72.)
            Assert.True(r.Forecast.Count <= 3 && r.Forecast.All(f => (f.Utc - r.Now.Utc).TotalHours <= WeatherModel.ForecastHours)
                        && r.Forecast.Zip(r.Forecast.Skip(1), (a, b) => b.ConeNm > a.ConeNm && (b.Utc - a.Utc).TotalHours == 24).All(x => x),
                        $"{r.Now.Label}: a forecast a day up to 72 h, its cone widening");
        }
        // Any longer forecast asked is held to 72 h; the same moment's reports come from the snapshot's cache.
        DateTime when = new DateTime(1985, 8, 20, 0, 0, 0, DateTimeKind.Utc);
        Assert.True(model.Storms(when, 240).All(r => r.Forecast.Count <= 3) && ReferenceEquals(model.Storms(when), model.Storms(when, 72)) && ReferenceEquals(model.Storms(when), model.Storms(when, 240)),
                    "the forecast clamped to 72 h; reports cached per moment");
        Assert.True(model.Storms(when, 24).All(r => r.Forecast.Count <= 1), "a shorter forecast asked: one day");
        var moved = reports.Where(r => r.Past.Count > 4).Select(r => GeoPoint.DistanceNm(r.Past[0].Point, r.Now.Point) / Math.Max(0.25, (r.Now.Utc - r.Born).TotalDays)).ToList();
        Assert.True(moved.Average() > 100, $"storms move: {moved.Average():0} nm a day on average");
        var gales = Enumerable.Range(0, 10).SelectMany(d => new WeatherModel(WeatherTheatre.Atlantic, 4).Storms(new DateTime(1972, 11, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(d))).Where(r => r.Kind == StormKind.Extratropical).ToList();
        Assert.True(gales.Count > 5 && gales.All(g => g.Now.WindKn >= WeatherModel.TrackedGaleKn - 1), $"November gales tracked in the Atlantic: {gales.Count}");
    }

    // Hold the Gap's climate (rework C): calmer summer seas in the GIUK gap and gales from September, Atlantic lows moving NE,
    // summer fog off Newfoundland and in the Barents Sea, the Aegean's meltemi in summer, the Black Sea's and the Baltic's winters.
    public static void TheAtlanticHasItsSummerCalmAndAutumnGales()
    {
        var atl = WeatherTheatre.Atlantic;
        var gap = new GeoPoint(62, -15);
        List<WeatherSample> july = Month(atl, gap, 7, 1972), october = Month(atl, gap, 10, 1972);
        double calm = Share(july, s => s.SeaState >= 7), gales = Share(october, s => s.SeaState >= 7);
        double fogBanks = Share(Month(atl, new GeoPoint(45, -50), 7, 1972), s => s.Fog), fogBarents = Share(Month(atl, new GeoPoint(73, 35), 7, 1972), s => s.Fog);
        List<WeatherSample> aegean = Month(atl, new GeoPoint(38, 25), 8, 1972);
        double meltemi = Share(aegean, s => From(s, "N", "NE", "NW"));
        double balticSnow = Share(Month(atl, new GeoPoint(57, 19), 1, 1973), s => s.Snow), balticJulySnow = Share(Month(atl, new GeoPoint(57, 19), 7, 1972), s => s.Snow);
        Console.WriteLine($"    GIUK sea state 7+: July {calm:P0}, October {gales:P0}; mean wind {july.Average(s => s.WindKnots):0} / {october.Average(s => s.WindKnots):0} kn; "
                          + $"fog Grand Banks Jul {fogBanks:P0}, Barents Jul {fogBarents:P0}; meltemi {meltemi:P0} at {aegean.Average(s => s.WindKnots):0} kn; Baltic snow Jan {balticSnow:P0}");
        Assert.True(gales > 2 * calm + 0.03 && october.Average(s => s.WindKnots) > july.Average(s => s.WindKnots) + 4, $"GIUK: gales {gales:P0} in October, {calm:P0} in July");
        Assert.True(fogBanks > 0.2 && fogBarents > 0.2, $"summer fog: Grand Banks {fogBanks:P0}, Barents {fogBarents:P0}");
        Assert.True(meltemi > 0.5 && aegean.Average(s => s.WindKnots) > 12 && Share(aegean, s => s.Precipitation) < 0.08, $"the meltemi: northerly {meltemi:P0}, dry");
        Assert.True(balticSnow > 0.1 && balticJulySnow == 0, $"Baltic snow in January {balticSnow:P0}, none in July");
        // The Atlantic's tracked gales move east-north-east (towards Iceland and Norway).
        var model = new WeatherModel(atl, 2);
        var lows = Enumerable.Range(0, 60).SelectMany(d => model.Storms(new DateTime(1972, 10, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(d)))
            .Where(r => r.Kind == StormKind.Extratropical && r.Past.Count >= 4 && r.Now.Point.Lon < 0).GroupBy(r => r.Id).Select(g => g.Last()).ToList();
        double ne = lows.Count(r => GeoPoint.BearingDeg(r.Past[0].Point, r.Now.Point) is double h && h > 20 && h < 120) / (double)lows.Count;
        Assert.True(lows.Count >= 10 && ne > 0.7, $"Atlantic gales tracking east-north-east: {ne:P0} of {lows.Count}");
        Assert.True(model.TropicalSeason("atlantic", 1972).Count(s => s.Born.Month >= 8 && s.Born.Month <= 10) >= 3, "hurricanes in August-October");
    }

    // ---------------------------------------------------------------------------------------------------------------------------------

    // (Seeded per game, so it varies) Each game's own seed (the per-game seed drawn at the start, CampaignState.GroupSeed, saved)
    // draws its own weather; the same game the same weather after a save and load; a game without one (older saves) the campaign's own
    // seed's, fixed.
    public static void EachGameDrawsItsOwnWeather()
    {
        CampaignDefinition def = Def("atlantic_1972_hold_the_gap");
        WeatherModel Of(int groupSeed) => WeatherModel.For(new CampaignState { Definition = def, GroupSeed = groupSeed });
        var points = Enumerable.Range(0, 60).Select(i => (new GeoPoint(40 + i % 30, -50 + i), def.start.AddHours(17 * i))).ToList();
        string Weather(WeatherModel m) => string.Join(";", points.Select(x => m.Battle(x.Item1, x.Item2).Describe()));
        Assert.True(Of(11).Seed == Of(11).Seed && Weather(Of(11)) == Weather(new WeatherModel(WeatherTheatre.Atlantic, Of(11).Seed, def.bounds)), "one game: the same weather");
        int differ = points.Count(x => Of(11).Battle(x.Item1, x.Item2).Describe() != Of(12).Battle(x.Item1, x.Item2).Describe());
        Assert.True(differ > points.Count / 2, $"two games: different weather at {differ} of {points.Count}");
        Assert.True(Of(0).Seed == DynamicCampaignMod.Core.Sim.Weather.SeedOf(def.Seed) && Of(0).Seed != Of(11).Seed, "an older save: the campaign's own seed");
        Assert.True(Of(11).Theatre == WeatherTheatre.Atlantic && WeatherModel.For(new CampaignState { Definition = Def("east_asia_1985") }).Theatre == WeatherTheatre.Pacific,
                    "campaign.json's theatre");
        CampaignState game = StateFactory.Create(def, RatingsTests.CatalogOf(1972), new StartOptions { GroupSeed = 11 });
        var header = new CampaignSave.Header { CampaignId = def.Id, CampaignName = def.name, Name = "Weather" };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(game, header), def, out _, out _);
        Assert.True(WeatherModel.SeedOf(loaded) == WeatherModel.SeedOf(game) && WeatherModel.SeedOf(game) == Of(11).Seed, "saved and loaded: the same weather seed");
    }

    // The theatre: campaign.json "weather" (validated), else the bounds.
    public static void TheTheatreComesFromTheCampaign()
    {
        Assert.True(Def("atlantic_1972_hold_the_gap").weather == "atlantic" && Def("east_asia_1985").weather == "pacific" && Def("pacific_1985_red_tide").weather == "pacific",
                    "the campaigns name their theatre");
        Assert.True(WeatherTheatre.Of(new CampaignDefinition { bounds = new GeoBounds { latMin = 29.5, latMax = 78, lonMin = -80, lonMax = 45 } }) == WeatherTheatre.Atlantic
                    && WeatherTheatre.Of(new CampaignDefinition { bounds = new GeoBounds { latMin = -47, latMax = 62, lonMin = 90, lonMax = 210 } }) == WeatherTheatre.Pacific
                    && WeatherTheatre.Of(new CampaignDefinition { weather = "Atlantic", bounds = new GeoBounds { latMin = -47, latMax = 62, lonMin = 90, lonMax = 210 } }) == WeatherTheatre.Atlantic,
                    "left out: from the bounds; named: as named");
        string json = TestPaths.CampaignForACopy("atlantic_1972_hold_the_gap").Replace("\"weather\": \"atlantic\"", "\"weather\": \"arctic\"");
        string folder = Path.Combine(Path.GetTempPath(), "dcm-tests", $"weather_{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "campaign.json"), json);
            string problem = null;
            try
            {
                CampaignDefinition.Load(Path.Combine(folder, "campaign.json"));
            }
            catch (InvalidDataException e)
            {
                problem = e.Message;
            }
            Assert.True(problem != null && problem.Contains("\"weather\"") && problem.Contains("arctic"), $"an unknown theatre is refused: {problem}");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        Assert.True(new WeatherModel(WeatherTheatre.Pacific, 1).ClimateName(Okhotsk, new DateTime(1985, 7, 10)) == "Sea of Okhotsk and the Kurils: summer fog"
                    && new WeatherModel(WeatherTheatre.Atlantic, 1).ClimateName(new GeoPoint(38, 25), new DateTime(1972, 8, 1)) == "Aegean Sea: the meltemi",
                    "climatology names for the overlay's tooltips");
    }

    // (Battles and every existing caller get the weather from the new model at their point and time) A contact's weather is the
    // game's model there and then, the deployment screen's and the mission's; the auto-resolve reads it the same way (a typhoon closes the
    // decks, fog cuts the eye); a test's preset still replaces it.
    public static void BattlesTakeTheirWeatherFromTheModel()
    {
        CampaignDefinition def = Def("east_asia_1985");
        Heightmap heights = Heightmap.Load(def.bounds, TestPaths.Heightmap);
        if (def.straits != null && def.straits.Count > 0)
            heights = heights.Carve(def.straits);
        CampaignState state = StateFactory.Create(def, RatingsTests.CatalogOf(1985), new StartOptions { GroupSeed = 77 });
        var sim = new CampaignSim(state, new NavGrid(heights, def.bounds), RatingsTests.CatalogOf(1985));
        WeatherModel model = WeatherModel.For(state);
        foreach (int i in Enumerable.Range(0, 40))
        {
            var e = new Engagement { Id = i, Point = new GeoPoint(5 + i, 120 + i * 0.7), At = def.start.AddHours(13 * i) };
            BattleWeather fromBattles = sim.Battles.WeatherOf(e), fromModel = model.Battle(e.Point, e.At);
            Assert.True(fromBattles.Describe() == fromModel.Describe() && fromBattles.Special == fromModel.Special, $"contact {i}: {fromBattles.Describe()} / {fromModel.Describe()}");
        }
        // The auto-resolve's reading of a typhoon from the model: decks closed, helicopters too.
        WeatherSystem storm = model.TropicalSeason("wpac", 1985).First(s => s.Track.Max(p => p.Vmax) >= 90);
        int top = Array.IndexOf(storm.Track, storm.Track.OrderByDescending(p => p.Vmax).First());
        DateTime when = storm.Born.AddHours(top * WeatherModel.StepHours);
        TrackPoint eye = storm.At(when);
        BattleWeather typhoon = model.Battle(GeoPoint.Offset(new GeoPoint(eye.Lat, eye.Lon), 0, eye.R * 1.2), when);
        Assert.True(typhoon.Typhoon && WeaponExchange.Grounded(typhoon, false, true) && WeaponExchange.Grounded(typhoon, true, true) && !WeaponExchange.Grounded(typhoon, false, false),
                    $"a typhoon from the model grounds what would launch: {typhoon.Describe()}");
        Assert.True(TestMenu.WeatherOf(TestWeather.Calm).SeaState == 1 && TestMenu.WeatherOf(TestWeather.Typhoon).Typhoon && TestMenu.WeatherOf(TestWeather.Scenario) == null,
                    "the test menu's presets as before");
    }

    // (Performance: "whole theatre grid < ~20 ms; cache per game hour; a single-point query cheap") The Pacific theatre at 0.5 degrees
    // (219 × 241 samples) at a new hour, a point at a new moment, a point at a known one. (A loose bound here: the machine varies; the
    // numbers are printed.)
    public static void TheOverlayGridIsFast()
    {
        var model = new WeatherModel(WeatherTheatre.Pacific, 8);
        model.Grid(model.Bounds, 0.5, Aug1985);
        var times = new List<double>();
        for (int h = 1; h <= 5; h++)
        {
            var sw = Stopwatch.StartNew();
            WeatherGrid g = model.Grid(model.Bounds, 0.5, Aug1985.AddHours(h));
            times.Add(sw.Elapsed.TotalMilliseconds);
            Assert.True(g.Samples.Length == 219 * 241, $"{g.Rows} × {g.Cols}");
        }
        var cached = Stopwatch.StartNew();
        model.Grid(model.Bounds, 0.5, Aug1985.AddHours(5));
        double again = cached.Elapsed.TotalMilliseconds;
        var point = Stopwatch.StartNew();
        for (int i = 0; i < 200; i++)
            model.At(new GeoPoint(30, 140), Aug1985.AddDays(3).AddMinutes(37 * i));
        double newMoment = point.Elapsed.TotalMilliseconds / 200;
        point.Restart();
        for (int i = 0; i < 5000; i++)
            model.At(new GeoPoint(-40 + i % 100, 95 + i / 50.0), Aug1985.AddDays(3));
        double knownMoment = point.Elapsed.TotalMilliseconds / 5000;
        double median = times.OrderBy(t => t).ElementAt(2);
        Console.WriteLine($"    grid 0.5 deg: median {median:0.0} ms (cached {again:0.00} ms); a point at a new moment {newMoment:0.00} ms, at a known one {knownMoment * 1000:0} us");
        Assert.True(median < 60 && again < 1 && newMoment < 3 && knownMoment < 0.05, $"grid {median:0.0} ms, point {newMoment:0.00} / {knownMoment:0.000} ms");
    }

    // (Rework C1: how often battles now happen in heavy weather against before, measured and reported) At each campaign's bases, every 6 h of
    // its first 90 days: how often the sea state is 5+, 7+, 8+ or a typhoon, and fog and rain, the model against the old per-square draw.
    // (Reported; asserted only loosely.)
    public static void HeavyWeatherBeforeAndAfter()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition def = Def(id);
            var model = new WeatherModel(WeatherTheatre.Of(def), 1234, def.bounds);
            var now = new List<BattleWeather>();
            var before = new List<BattleWeather>();
            foreach (BaseDefinition b in def.bases)
                for (int h = 0; h < 90 * 24; h += 6)
                {
                    var p = new GeoPoint(b.lat, b.lon);
                    DateTime t = def.start.AddHours(h);
                    now.Add(model.Battle(p, t));
                    before.Add(WeatherLegacy.At(p, t, DynamicCampaignMod.Core.Sim.Weather.SeedOf(def.Seed)));
                }
            string Stats(List<BattleWeather> l) =>
                $"SS5+ {l.Count(w => w.SeaState >= 5) / (double)l.Count:P0}, SS7+ {l.Count(w => w.SeaState >= 7) / (double)l.Count:P1}, SS8+/typhoon {l.Count(w => w.SeaState >= 8 || w.Typhoon) / (double)l.Count:P1} "
                + $"(typhoon {l.Count(w => w.Typhoon) / (double)l.Count:P1}), fog {l.Count(w => w.Fog) / (double)l.Count:P0}, rain/snow {l.Count(w => w.Rain || w.Snow) / (double)l.Count:P0}, mean wind {l.Average(w => w.WindKnots):0.0} kn";
            Console.WriteLine($"    {id} ({def.bases.Count} bases, 90 days): now {Stats(now)}");
            Console.WriteLine($"    {new string(' ', id.Length)}  before {Stats(before)}");
            Assert.True(now.Count(w => w.SeaState >= 8 || w.Typhoon) < now.Count * 0.15, $"{id}: decks closed in under 15 % of moments");
        }
    }
}
