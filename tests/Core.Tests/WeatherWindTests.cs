using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// (F3, F4) The wind particles' engine (WindParticles, WindField, ViewAffine: the map's streaks drawn Windy's way) and the storms
// that form during a game, with nothing of the game in them.
internal static class WeatherWindTests
{
    private static readonly DateTime Aug1985 = new DateTime(1985, 8, 15, 6, 0, 0, DateTimeKind.Utc);

    // A 1920 × 1080 view, 64 px a degree, centred on 30°N 135°E (y down), as the map's three projections give it.
    private static ViewAffine View(double heading = 0)
    {
        double c = Math.Cos(heading), s = Math.Sin(heading);
        (double X, double Y) Px(double lat, double lon)
        {
            double x = 64 * (lon - 135), y = -64 * (lat - 30);
            return (960 + x * c - y * s, 540 + x * s + y * c);
        }
        return ViewAffine.Fit(30, 135, -5, 5, Px(30, 135), Px(30, 140), Px(25, 135)).CentredAt(960, 540);
    }

    // The fit is the map's: a place and back (any heading); the centre's longitude its Lon0, a turn away the same place on screen.
    public static void TheViewAffineIsTheMapsProjection()
    {
        foreach (double heading in new[] { 0, 0.4 })
        {
            ViewAffine v = View(heading);
            v.Project(30, 135, out double x, out double y);
            Assert.True(Math.Abs(x - 960) < 1e-6 && Math.Abs(y - 540) < 1e-6 && Math.Abs(v.Lon0 - 135) < 1e-6, $"centre at ({x:0.00}, {y:0.00}), Lon0 {v.Lon0}");
            v.Project(20.5, 150.25, out x, out y);
            v.Unproject(x, y, out double lat, out double lon);
            Assert.True(Math.Abs(lat - 20.5) < 1e-9 && Math.Abs(lon - 150.25) < 1e-9, $"back to {lat}, {lon}");
        }
        ViewAffine flat = View();
        flat.Project(30, 136, out double ex, out double ey);
        Assert.True(Math.Abs(ex - 1024) < 1e-6 && Math.Abs(ey - 540) < 1e-6, "a degree east 64 px right");
        Assert.True(flat.SameScale(View()) && !flat.SameScale(View(0.4)), "the same zoom and heading told");
    }

    // The map's points are floats (Noesis): fits a pan apart, their points rounded through float as the map gives
    // them, at the theatre's zoom and deep in, are the same scale (the trails shifted, not cleared); a zoom step of 1 % or a turn is not.
    // Keeping the last fit's scale (WithLinearOf) moves the picture by the pan alone, the new fit's centre where it was.
    public static void TheViewAffineSurvivesFloatMaths()
    {
        foreach (double pxPerDeg in new[] { 20.0, 64.0, 3000.0 })
        {
            ViewAffine Floats(double centreLat, double centreLon, double scale, double heading)
            {
                double c = Math.Cos(heading), s = Math.Sin(heading);
                (double X, double Y) Px(double lat, double lon)
                {
                    double x = scale * (lon - centreLon), y = -scale * (lat - centreLat);
                    return ((float)(960 + x * c - y * s), (float)(540 + x * s + y * c));
                }
                return ViewAffine.Fit(centreLat, centreLon, -5, 5, Px(centreLat, centreLon), Px(centreLat, centreLon + 5), Px(centreLat - 5, centreLon)).CentredAt(960, 540);
            }
            ViewAffine a = Floats(30.123456, 135.987654, pxPerDeg, 0);
            for (int k = 1; k <= 20; k++)
            {
                ViewAffine b = Floats(30.123456 + k * 0.0137, 135.987654 - k * 0.0219, pxPerDeg, 0);
                Assert.True(b.SameScale(a) && a.SameScale(b), $"{pxPerDeg} px/deg, pan {k}: the same scale");
                ViewAffine kept = b.WithLinearOf(a, 960, 540);
                Assert.True(kept.Ax == a.Ax && kept.By == a.By, "the last scale kept exactly");
                b.Unproject(960, 540, out double lat, out double lon);
                kept.Project(lat, lon, out double x, out double y);
                Assert.True(Math.Abs(x - 960) < 1e-6 && Math.Abs(y - 540) < 1e-6, $"the new centre at ({x:0.000}, {y:0.000})");
                a.Project(lat, lon, out double ox, out double oy);
                Assert.True(Math.Abs(ox - 960 + pxPerDeg * k * 0.0219) < 0.05 + pxPerDeg * 1e-4 && Math.Abs(oy - 540 + pxPerDeg * k * 0.0137) < 0.05 + pxPerDeg * 1e-4,
                    $"{pxPerDeg} px/deg: the pan ({ox - 960:0.000}, {oy - 540:0.000})");
            }
            Assert.True(!Floats(30, 135, pxPerDeg * 1.01, 0).SameScale(a) && !Floats(30, 135, pxPerDeg, 0.01).SameScale(a), $"{pxPerDeg} px/deg: a zoom or a turn told");
        }
    }

    // The next hour's grid of the same size filled into the same arrays.
    public static void TheWindFieldReusesItsArrays()
    {
        var model = new WeatherModel(WeatherTheatre.Pacific, 4);
        var area = new GeoBounds { latMin = 0, latMax = 20, lonMin = 120, lonMax = 150 };
        WindField first = WindField.Of(model.Grid(area, 0.5, Aug1985));
        float[] u = first.U;
        WeatherGrid later = model.Grid(area, 0.5, Aug1985.AddHours(6));
        WindField second = WindField.Of(later, first);
        Assert.True(ReferenceEquals(second, first) && ReferenceEquals(second.U, u) && second.U[100] == (float)later.Samples[100].WindU, "the same arrays, the new wind");
        WindField other = WindField.Of(model.Grid(new GeoBounds { latMin = 0, latMax = 10, lonMin = 120, lonMax = 150 }, 0.5, Aug1985), first);
        Assert.True(!ReferenceEquals(other, first) && other.Rows == 21, "another size: new arrays");
    }

    // The field reads as the frame's own wind (WeatherFrame.WindAt), a longitude in another turn the same.
    public static void TheWindFieldReadsAsTheFrame()
    {
        var model = new WeatherModel(WeatherTheatre.Pacific, 4);
        var area = new GeoBounds { latMin = 0, latMax = 50, lonMin = 110, lonMax = 190 };
        WeatherGrid grid = model.Grid(area, 0.5, Aug1985);
        var frame = new WeatherFrame { Grid = grid };
        WindField field = WindField.Of(grid);
        var random = new Random(3);
        for (int i = 0; i < 200; i++)
        {
            double lat = 0.3 + random.NextDouble() * 49.4, lon = 110.3 + random.NextDouble() * 79.4;
            var (u, v, inside) = frame.WindAt(lat, lon);
            bool read = field.Sample(lat, lon, out float fu, out float fv);
            Assert.True(inside && read && Math.Abs(fu - u) < 1e-3 && Math.Abs(fv - v) < 1e-3, $"{lat:0.00},{lon:0.00}: {u:0.00},{v:0.00}");
            Assert.True(field.Sample(lat, lon - 360, out float tu, out _) && Math.Abs(tu - fu) < 1e-4, "a turn west the same");
        }
        Assert.True(!field.Sample(60, 150, out _, out _) && !field.Sample(20, 100, out _, out _), "outside the grid: nothing");
    }

    // In a steady 20 kn westerly: as many streaks as the view's area asks (thousands, not the old 380), each one strip going east by
    // PixelsPerKnotSecond × 20 × dt on screen, its head in the view; born only within the theatre's latitudes; calm air fainter.
    public static void TheStreaksFollowTheWind()
    {
        int rows = 101, cols = 161;
        var u = Enumerable.Repeat(20f, rows * cols).ToArray();
        var v = new float[rows * cols];
        var field = new WindField(u, v, 0, 110, 0.5, rows, cols);
        var p = new WindParticles();
        ViewAffine view = View();
        double dt = 1 / 60.0;
        for (int f = 0; f < 120; f++)
            p.Step(field, view, 1920, 1080, dt, 1.5, 0.6, 22, 38);
        Assert.True(p.Count == WindParticles.Wanted(1920, 1080) && p.Count >= 3000, $"{p.Count} streaks");
        int drawn = 0;
        for (int i = 0; i < p.Count; i++)
        {
            int k = i * WindParticles.VerticesPer * 3;
            float x0 = p.Positions[k + 3], y0 = p.Positions[k + 4], x1 = p.Positions[k + 12], y1 = p.Positions[k + 13];
            if (p.Colours[i * WindParticles.VerticesPer + 4] == 0)
                continue;
            drawn++;
            Assert.True(Math.Abs(x1 - x0 - 1.5 * 20 * dt) < 1e-3 && Math.Abs(y1 - y0) < 1e-3, $"a step of ({x1 - x0:0.000}, {y1 - y0:0.000}) px");
            Assert.True(x1 >= -8 && x1 <= 1928 && y1 >= -8 && y1 <= 1088, $"head at ({x1:0}, {y1:0})");
            view.Unproject(x1, y1, out double lat, out _);
            Assert.True(lat >= 22 - 0.01 && lat <= 38 + 0.01, $"born within the theatre's latitudes: {lat:0.00}");
            // (The strip's edges either side of the line, transparent; the centre lit.)
            Assert.True(p.Colours[i * WindParticles.VerticesPer] == 0 && Math.Abs(p.Positions[k + 1] - y0 - 0.6) < 1e-3, "edges across the line");
        }
        Assert.True(drawn > p.Count * 0.6, $"{drawn} of {p.Count} drawn this frame");
        // (A calm: the same streaks, fainter.)
        var calm = new WindParticles();
        var still = new WindField(Enumerable.Repeat(2f, rows * cols).ToArray(), v, 0, 110, 0.5, rows, cols);
        for (int f = 0; f < 120; f++)
            calm.Step(still, view, 1920, 1080, dt, 1.5, 0.6, 22, 38);
        uint Brightest(WindParticles w) => Enumerable.Range(0, w.Count).Select(i => w.Colours[i * WindParticles.VerticesPer + 4] & 0xFF).Max();
        Assert.True(Brightest(calm) < Brightest(p) * 0.6, $"calm {Brightest(calm)}, 20 kn {Brightest(p)}");
    }

    // (F3, the measurement) What a frame of particles costs the CPU, the old way and the new: the old engine (as it was in
    // WeatherMapLayer: WeatherFrame.WindAt through GeoBounds.Continuous, a trail of 8 points, 9 projections a particle to place the trail;
    // the projection here the cheap affine, the game's MapBase.LocationToView dearer, and Noesis' tessellation of the four Paths not counted
    // at all) at its 380 and at the new count, and the new engine (the strips for the mesh written too). The real Pacific grid of a
    // typhoon season's day, a 1920 × 1080 view over it.
    public static void WeatherWindCostAFrame()
    {
        GeoBounds area = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")).bounds;
        var model = new WeatherModel(WeatherTheatre.Pacific, 4, area);
        WeatherGrid grid = model.Grid(area, 0.5, Aug1985);
        var frame = new WeatherFrame { Grid = grid };
        ViewAffine view = View();
        const int frames = 600;
        double dt = 1 / 60.0;

        double OldMs(int count)
        {
            var old = new OldParticles(count, area);
            for (int f = 0; f < 60; f++)
                old.Step(frame, view, dt);
            var clock = Stopwatch.StartNew();
            for (int f = 0; f < frames; f++)
                old.Step(frame, view, dt);
            return clock.Elapsed.TotalMilliseconds / frames;
        }

        var engine = new WindParticles();
        WindField field = WindField.Of(grid);
        for (int f = 0; f < 60; f++)
            engine.Step(field, view, 1920, 1080, dt, 1.5, 0.6, area.latMin, area.latMax);
        var newClock = Stopwatch.StartNew();
        for (int f = 0; f < frames; f++)
            engine.Step(field, view, 1920, 1080, dt, 1.5, 0.6, area.latMin, area.latMax);
        double newMs = newClock.Elapsed.TotalMilliseconds / frames;
        var fieldClock = Stopwatch.StartNew();
        WindField.Of(grid);
        double fieldMs = fieldClock.Elapsed.TotalMilliseconds;
        double old380 = OldMs(380), oldMany = OldMs(engine.Count);
        Console.WriteLine($"    wind particles a frame on the CPU: old engine 380 arrows {old380:0.000} ms (+ Noesis tessellating ~2660 segments, not measurable here),"
                          + $" old engine at {engine.Count} {oldMany:0.000} ms; new engine {engine.Count} streaks {newMs:0.000} ms (strips written);"
                          + $" the field's copy once an hour {fieldMs:0.00} ms ({grid.Rows} x {grid.Cols})");
        Assert.True(newMs < 3, $"the new engine within 3 ms a frame: {newMs:0.000}");
    }

    // The old engine, as WeatherMapLayer had it (for the measurement only).
    private sealed class OldParticles
    {
        private const int TrailPoints = 8;
        private readonly int _n;
        private readonly GeoBounds _bounds;
        private readonly double[] _lat, _lon, _age, _life;
        private readonly double[,] _tLat, _tLon;
        private readonly int[] _tCount;
        private readonly Random _random = new Random(1985);
        private double _clock;
        public double Sink;

        public OldParticles(int n, GeoBounds bounds)
        {
            _n = n;
            _bounds = bounds;
            _lat = new double[n]; _lon = new double[n]; _age = new double[n]; _life = new double[n];
            _tLat = new double[n, TrailPoints]; _tLon = new double[n, TrailPoints];
            _tCount = new int[n];
            for (int i = 0; i < n; i++)
                Spawn(i);
        }

        private void Spawn(int i)
        {
            _lat[i] = 22 + _random.NextDouble() * 16;
            _lon[i] = 120 + _random.NextDouble() * 30;
            _life[i] = 1.5 + _random.NextDouble() * 2;
            _age[i] = 0;
            _tCount[i] = 1;
            _tLat[i, 0] = _lat[i];
            _tLon[i, 0] = _lon[i];
        }

        public void Step(WeatherFrame frame, in ViewAffine view, double dt)
        {
            _clock += dt;
            bool push = _clock >= 0.07;
            if (push)
                _clock = 0;
            double step = 1.5 * dt / 64;
            for (int i = 0; i < _n; i++)
            {
                _age[i] += dt;
                double lon = _lon[i] + 360.0 * GeoPoint.TurnNearest(_lon[i], 135);
                var (u, v, inside) = frame.WindAt(_lat[i], _bounds.Continuous(lon));
                if (!inside || _age[i] > _life[i] || _lat[i] < 22 || _lat[i] > 38 || lon < 120 || lon > 150)
                {
                    Spawn(i);
                    continue;
                }
                _lat[i] += v * step;
                _lon[i] += u * step;
                if (push)
                {
                    int n = _tCount[i];
                    if (n == TrailPoints)
                    {
                        for (int k = 1; k < TrailPoints; k++)
                        {
                            _tLat[i, k - 1] = _tLat[i, k];
                            _tLon[i, k - 1] = _tLon[i, k];
                        }
                        n--;
                    }
                    _tLat[i, n] = _lat[i];
                    _tLon[i, n] = _lon[i];
                    _tCount[i] = n + 1;
                }
            }
            for (int i = 0; i < _n; i++)
            {
                view.Project(_lat[i], _lon[i], out double x, out double y);
                Sink += x + y;
                for (int k = 0; k < _tCount[i]; k++)
                {
                    view.Project(_tLat[i, k], _tLon[i, k], out x, out y);
                    Sink += x - y;
                }
            }
        }
    }

    // (F4: storms that form during the campaign get their card, track and cone like the starting ones) Hour by hour
    // through three weeks of a typhoon season: every storm that forms after the first hour is in the hour's storms (the cards') the hour
    // the map first draws it (the frame's storms, forecastHours 0: the same storms, the same order), with its forecast and a cone; none
    // leaves and comes back. The panel now asks the model's storms of the hour whether a storm has a card (WeatherViewModel.HasCard), not
    // its strip, refreshed later.
    public static void WeatherStormsFormingLaterAreTracked()
    {
        GeoBounds area = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985")).bounds;
        var model = new WeatherModel(WeatherTheatre.Pacific, 4, area);
        var start = new DateTime(1985, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        var seen = new HashSet<string>(model.Storms(start).Select(r => r.Id));
        var last = new HashSet<string>(seen);
        int formed = 0, tropical = 0;
        for (int h = 1; h < 24 * 21; h++)
        {
            DateTime t = start.AddHours(h);
            IReadOnlyList<StormReport> cards = model.Storms(t), drawn = model.Storms(t, 0);
            Assert.True(cards.Select(r => r.Id).SequenceEqual(drawn.Select(r => r.Id)), $"{t:u}: the map's storms are the cards'");
            foreach (StormReport r in cards)
            {
                Assert.True(last.Contains(r.Id) || !seen.Contains(r.Id), $"{t:u}: {r.Id} came back after a gap");
                if (!seen.Add(r.Id))
                    continue;
                formed++;
                if (r.Kind == StormKind.Tropical)
                    tropical++;
                bool lives = r.Dies > t.AddHours(24);
                Assert.True(!lives || r.Forecast.Count > 0 && StormCard.ConeOf(r).Count > 20, $"{t:u}: {r.Id} formed with its forecast {r.Forecast.Count} and cone");
                Assert.True(StormCard.Of(r).Id == r.Id && r.Past.All(p => p.Utc < t), $"{t:u}: {r.Id}'s card and past");
            }
            last = new HashSet<string>(cards.Select(r => r.Id));
        }
        Assert.True(formed >= 5 && tropical >= 1, $"{formed} storms formed during the three weeks ({tropical} tropical)");
    }

    // ((Globe map, package 4) The globe's view (ViewAffine.OnSphere): the disc 400 px across the radius in a 1920 × 1080 view about
    // 30N 135E (the map's MapToViewMatrix: scale, y flipped, the view's middle), as the game's orthographic map gives it.
    private const double SphereRadiusPx = 400;

    private static ViewAffine SphereView(double centreLat = 30, double centreLon = 135)
    {
        double s = SphereRadiusPx / GlobeFraming.EarthRadiusM;
        return ViewAffine.OnSphere(centreLat, centreLon, s, 0, 0, -s, 960, 540);
    }

    // A whole world of wind, `kn` east everywhere.
    private static WindField WorldWind(float kn)
    {
        int rows = 33, cols = 73;
        return new WindField(Enumerable.Repeat(kn, rows * cols).ToArray(), new float[rows * cols], -80, 0, 5, rows, cols);
    }

    // The sphere's view is the projection: the centre at the view's middle, a place there and back, the far side NaN, off the disc NaN; the
    // flat map's affine untouched (not Sphere).
    public static void WindSphereViewIsTheGlobe()
    {
        ViewAffine v = SphereView();
        Assert.True(v.Sphere && !View().Sphere, "the globe's view is Sphere, the flat fit is not");
        v.Project(30, 135, out double x, out double y);
        Assert.True(Math.Abs(x - 960) < 1e-6 && Math.Abs(y - 540) < 1e-6, $"the centre at ({x:0.00}, {y:0.00})");
        v.Project(40, 150, out x, out y);
        Assert.True(x > 960 && y < 540, $"north-east of the centre: right and up ({x:0}, {y:0})");
        v.Unproject(x, y, out double lat, out double lon);
        Assert.True(Math.Abs(lat - 40) < 1e-6 && Math.Abs(lon - 150) < 1e-6, $"back to {lat}, {lon}");
        v.Project(-30, 315, out x, out y);
        Assert.True(double.IsNaN(x) && double.IsNaN(y), "the antipode: NaN");
        v.Unproject(5, 5, out lat, out lon);
        Assert.True(double.IsNaN(lat) && double.IsNaN(lon), "the view's corner, off the disc: NaN");
    }

    // ((Package 4) A view turned by a heading (the game's matrix: scale, y flipped, then Matrix.Rotate: m11 = s cos,
    // m12 = s sin, m21 = s sin, m22 = -s cos): the centre still at the middle, a place there and back, the same distance from the middle as
    // unturned, turned about it by the heading; the far side still NaN.)
    public static void WindSphereViewWithAHeading()
    {
        double s = SphereRadiusPx / GlobeFraming.EarthRadiusM, angle = 30 * Math.PI / 180, c = Math.Cos(angle), sn = Math.Sin(angle);
        ViewAffine turned = ViewAffine.OnSphere(30, 135, s * c, s * sn, s * sn, -s * c, 960, 540), level = SphereView();
        turned.Project(30, 135, out double x, out double y);
        Assert.True(Math.Abs(x - 960) < 1e-6 && Math.Abs(y - 540) < 1e-6, $"the centre at ({x:0.00}, {y:0.00})");
        turned.Project(40, 150, out x, out y);
        level.Project(40, 150, out double lx, out double ly);
        double rt = Math.Atan2(y - 540, x - 960), rl = Math.Atan2(ly - 540, lx - 960);
        Assert.True(Math.Abs(Math.Sqrt((x - 960) * (x - 960) + (y - 540) * (y - 540)) - Math.Sqrt((lx - 960) * (lx - 960) + (ly - 540) * (ly - 540))) < 1e-6,
                    "the same distance from the middle");
        double turn = Math.IEEERemainder(rt - rl, 2 * Math.PI);
        Assert.True(Math.Abs(Math.Abs(turn) - angle) < 1e-6, $"turned by the heading ({turn * 180 / Math.PI:0.00} degrees)");
        turned.Unproject(x, y, out double lat, out double lon);
        Assert.True(Math.Abs(lat - 40) < 1e-6 && Math.Abs(lon - 150) < 1e-6, $"back to {lat}, {lon}");
        turned.Project(-30, 315, out x, out _);
        Assert.True(double.IsNaN(x), "the antipode: NaN");
    }

    // A fast wind blowing streaks over the limb: every strip written is finite and on the disc (a step behind the horizon kills or respawns
    // the particle, NaN never reaches the mesh), births only on the disc (those off it counted and tried again), and as many streaks as the
    // view's area asks.
    public static void WindOnTheSphereNeverLeavesTheDisc()
    {
        var p = new WindParticles();
        ViewAffine view = SphereView();
        WindField field = WorldWind(120);
        double dt = 1 / 30.0;
        for (int f = 0; f < 240; f++)
            p.Step(field, view, 1920, 1080, dt, 1.5, 0.6, -80, 80);
        Assert.True(p.Count == WindParticles.Wanted(1920, 1080), $"{p.Count} streaks");
        Assert.True(p.SpawnsOffDisc > 0 && p.SpawnsOffDisc < p.Spawns, $"{p.SpawnsOffDisc} of {p.Spawns} births off the disc");
        int drawn = 0;
        for (int i = 0; i < p.Count; i++)
        {
            int k = i * WindParticles.VerticesPer * 3;
            for (int j = 0; j < WindParticles.VerticesPer * 3; j++)
                Assert.True(!float.IsNaN(p.Positions[k + j]), $"streak {i}: no NaN in its strip");
            if (p.Colours[i * WindParticles.VerticesPer + 4] == 0)
                continue;
            drawn++;
            double hx = p.Positions[k + 12] - 960, hy = p.Positions[k + 13] - 540;
            Assert.True(Math.Sqrt(hx * hx + hy * hy) <= SphereRadiusPx + 1, $"streak {i}'s head on the disc ({hx:0}, {hy:0})");
        }
        Assert.True(drawn > p.Count / 4, $"{drawn} of {p.Count} streaks drawn");
    }

    // (The drift east on the globe: the same knots move a streak the same pixels on screen at 60N as at the equator
    // near the centre's meridian (the east step divided by each particle's cos(lat)), not twice as fast in degrees as the flat step would.
    public static void WindOnTheSphereDriftsByTheLatitude()
    {
        foreach (double lat in new[] { 0.0, 60.0 })
        {
            var p = new WindParticles();
            ViewAffine view = SphereView(lat, 135);
            p.Step(WorldWind(20), view, 1920, 1080, 1 / 60.0, 1.5, 0.6, -80, 80);
            p.Step(WorldWind(20), view, 1920, 1080, 1 / 60.0, 1.5, 0.6, -80, 80);
            double sum = 0;
            int n = 0;
            for (int i = 0; i < p.Count; i++)
            {
                int k = i * WindParticles.VerticesPer * 3;
                if (p.Colours[i * WindParticles.VerticesPer + 4] == 0)
                    continue;
                double x0 = p.Positions[k + 3] - 960, y0 = p.Positions[k + 4] - 540;
                // (Near the view's centre only: the projection's own squeeze grows towards the limb.)
                if (Math.Sqrt(x0 * x0 + y0 * y0) > 40)
                    continue;
                double dx = p.Positions[k + 12] - p.Positions[k + 3], dy = p.Positions[k + 13] - p.Positions[k + 4];
                sum += Math.Sqrt(dx * dx + dy * dy);
                n++;
            }
            double expected = 1.5 * 20 / 60.0;
            Assert.True(n > 0 && Math.Abs(sum / n - expected) < expected * 0.05, $"at {lat}N: {sum / Math.Max(1, n):0.000} px a step near the centre, {expected:0.000} expected ({n} streaks)");
        }
    }
}
