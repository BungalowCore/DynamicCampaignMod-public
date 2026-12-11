using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C1: a moving weather field and tracked storms) The campaign's weather: one model per game (its theatre's climatology,
    // WeatherClimate, and the game's weather seed), asked for the weather at any place and moment. Everything is computed from the seed
    // and the time, not stepped: a battle at a point, the overlay's grid (C2) and a forecast days ahead all read the same function, so
    // they agree, and nothing is saved but the seed. What it is made of, at a place and moment:
    // 1. the climate there (ClimateField: the regions' monthly rows blended, the date interpolated between mid-months): the prevailing
    //    wind, the chances of rain, thunder, snow and fog, the mean cloud and pressure;
    // 2. moving weather systems (WeatherSystem): weak lows and highs and the tracked gale lows, born in each 10-degree square at the
    //    climate's daily rates, and the tropical cyclones of each basin's season, born at the basins' monthly counts. Each has a whole
    //    track computed when it is born (6-hourly steps along the steering flow, Steering: easterlies under the subtropical ridge,
    //    westerlies poleward of it, so typhoons run WNW and recurve NE, Atlantic depressions run NE past Iceland), deepens and fills
    //    over its life (3-7 days for the storms), and adds its own wind (cyclonic round a low, with inflow), pressure and moisture
    //    around its centre. Tropical cyclones weaken over land (coarse land boxes) and turn extratropical over cold water (CoolLat);
    // 3. a coherent random part (WeatherNoise.Flow): the wind's gusts and shifts, the rain and cloud, fog banks and the cold, smooth in
    //    space (about 300 nm features) and time (evolving over a day), drifting with the steering flow, each exactly N(0,1) so the
    //    long-run chances stay the climate's.
    // A sample (WeatherSample) combines them; BattleWeather (the mission's terms) is made from it, so the map and the battles see the
    // same weather. Caches: one snapshot per moment asked (the systems alive then, binned by place), each day's newborn systems and each
    // basin's season; nothing in the caches changes a result.
    internal sealed class WeatherModel
    {
        public readonly WeatherTheatre Theatre;
        public readonly int Seed;
        public readonly GeoBounds Bounds;
        private readonly ulong _seed;
        private readonly double _lonCentre;
        private readonly object _lock = new object();

        // The genesis area: the theatre's bounds widened by this much (systems born upwind drift in).
        public const double GenesisMarginDeg = 15, CellDeg = 10, BinDeg = 5;
        public const double StepHours = 6;
        // The forecast (rework C: a forecast as on Windy; it stays accurate, the model's true future, but
        // reaches 72 h at most): every 24 h (+24, +48, +72), its cone widening by the day. Any forecast length asked is held to this.
        public const int ForecastHours = 72;
        public const double ConeStartNm = 25, ConePerDayNm = 55;
        // A tropical cyclone's wind that makes a battle's weather "Typhoon" (BattleWeather.Typhoon: decks and airfields closed): a
        // typhoon or hurricane (64 kn or more) whose own wind there is 41 kn or more (sea state 8, where decks close anyway;
        // at 48 kn a place saw a typhoon a fifth as often as the climatology's typhoon days, Okinawa ~0.5-1 day a season).
        // A tropical cyclone's wind beyond its eye wall falls as (Rm/r)^ProfileExponent (a modified Rankine vortex).
        public const double ProfileExponent = 0.5;
        public const double TyphoonKn = 64, TyphoonLocalKn = 41, GaleKn = 34, StormKn = 48, TrackedGaleKn = 30;

        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public WeatherModel(WeatherTheatre theatre, int seed, GeoBounds bounds = null)
        {
            Theatre = theatre ?? WeatherTheatre.Pacific;
            Seed = seed;
            Bounds = bounds ?? Theatre.DefaultBounds;
            _seed = WeatherNoise.Mix((ulong)(uint)seed ^ ((ulong)Theatre.Id.Aggregate(17, (h, c) => unchecked(h * 31 + c)) << 32));
            _lonCentre = (Bounds.lonMin + Bounds.lonMax) / 2;
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // The model of a game, shared (a few kept): its theatre (campaign.json "weather", else its bounds) and its weather seed.
        // (Keyed by value, no string built per call: the battles and briefings ask often.)
        private static readonly Dictionary<(string, int, double, double, double, double), WeatherModel> Models = new Dictionary<(string, int, double, double, double, double), WeatherModel>();

        public static WeatherModel For(CampaignState state) => For(state.Definition, SeedOf(state));

        public static WeatherModel For(CampaignDefinition definition, int seed)
        {
            WeatherTheatre theatre = WeatherTheatre.Of(definition);
            GeoBounds b = definition?.bounds ?? theatre.DefaultBounds;
            var key = (theatre.Id, seed, b.latMin, b.latMax, b.lonMin, b.lonMax);
            lock (Models)
            {
                if (Models.TryGetValue(key, out WeatherModel model))
                    return model;
                if (Models.Count >= 8)
                    Models.Clear();
                return Models[key] = new WeatherModel(theatre, seed, b);
            }
        }

        // (Rework C1: seeded per game so it varies) A game's weather seed: from the per-game seed drawn when it started and saved
        // (CampaignState.GroupSeed, rework B1: one seed per game, salted here so that the weather and the groups' draws don't move
        // together); 0 (a save from before B1, a test's state): the campaign's own seed, which the battles' weather used before, so an
        // older game keeps one weather from its load on. Nothing new is saved.
        public static int SeedOf(CampaignState state) =>
            state.GroupSeed != 0 ? Weather.SeedOf("weather/" + state.GroupSeed.ToString(System.Globalization.CultureInfo.InvariantCulture)) : Weather.SeedOf(state.Definition.Seed);

        // ---------------------------------------------------------------------------------------------------------------------------
        // The public queries (C2's overlay and forecast, C3's effects, the battles).

        // The weather at a place and moment.
        public WeatherSample At(GeoPoint p, DateTime utc)
        {
            Snapshot s = SnapshotAt(utc);
            RowContext row = ContextOf(s, p.Lat);
            return Compose(s, row, Bounds.Continuous(p.Lon));
        }

        // A battle's weather (the mission's terms) there and then: what At gives.
        public BattleWeather Battle(GeoPoint p, DateTime utc) => At(p, utc).ToBattle();

        // The weather on a grid (C2's overlay: rows from latMin north, columns from lonMin east, every `stepDeg`), all at one moment, the
        // same values At gives at those points. The last grids asked are kept (the overlay asks again each frame within a game hour).
        // Longitudes are the campaign's continuous ones (Pearl Harbor at 202, not -158), as the systems' and the
        // samples' are: a grid given in -180..180 is put back in the theatre per column (GeoBounds.Continuous), as At does; the grid's
        // LonMin stays as asked.
        public WeatherGrid Grid(GeoBounds area, double stepDeg, DateTime utc)
        {
            if (stepDeg <= 0)
                throw new ArgumentOutOfRangeException(nameof(stepDeg));
            var key = new WeatherGrid.GridKey(area.latMin, area.latMax, area.lonMin, area.lonMax, stepDeg, utc.Ticks);
            lock (_lock)
            {
                foreach (WeatherGrid g in _grids)
                    if (g.Key.Equals(key))
                        return g;
            }
            Snapshot s = SnapshotAt(utc);
            int rows = (int)Math.Floor((area.latMax - area.latMin) / stepDeg + 1e-9) + 1;
            int cols = (int)Math.Floor((area.lonMax - area.lonMin) / stepDeg + 1e-9) + 1;
            var grid = new WeatherGrid(key, area.latMin, area.lonMin, stepDeg, rows, cols, utc);
            // (Rows in parallel: each sample reads only the snapshot, built before. What a latitude shares is worked out once a row.)
            System.Threading.Tasks.Parallel.For(0, rows, r =>
            {
                RowContext row = ContextOf(s, area.latMin + r * stepDeg);
                for (int c = 0; c < cols; c++)
                    grid.Samples[r * cols + c] = Compose(s, row, Bounds.Continuous(area.lonMin + c * stepDeg));
            });
            lock (_lock)
            {
                _grids.Insert(0, grid);
                if (_grids.Count > 2)
                    _grids.RemoveAt(_grids.Count - 1);
            }
            return grid;
        }

        private readonly List<WeatherGrid> _grids = new List<WeatherGrid>();

        // The tracked storms alive at a moment (tropical cyclones and gale lows) within the theatre (its bounds widened by 5 degrees): their
        // track so far (every 6 h from genesis, then now), and the forecast every 24 h up to `forecastHours` ahead (at most
        // ForecastHours, 72 h) while they live, with the cone's radius. The forecast is the model's own future (what At will
        // give then: "the forecast stays accurate"); the cone is the display's uncertainty. Worked out once per moment and forecast length
        // and kept with the moment's snapshot (C2 asks every frame): the reports are shared, read-only to the callers.
        public IReadOnlyList<StormReport> Storms(DateTime utc, int forecastHours = ForecastHours)
        {
            utc = Sane(utc);
            int hours = Math.Max(0, Math.Min(ForecastHours, forecastHours));
            Snapshot s = SnapshotAt(utc);
            lock (s)
            {
                if (s.Storms.TryGetValue(hours, out IReadOnlyList<StormReport> cached))
                    return cached;
            }
            IReadOnlyList<StormReport> built = BuildStorms(s, utc, hours);
            lock (s)
            {
                if (!s.Storms.ContainsKey(hours))
                    s.Storms[hours] = built;
                return s.Storms[hours];
            }
        }

        private IReadOnlyList<StormReport> BuildStorms(Snapshot s, DateTime utc, int forecastHours)
        {
            var reports = new List<StormReport>();
            foreach (Active a in s.Actives)
            {
                WeatherSystem sys = a.System;
                if (sys.Kind != SystemKind.Tropical && sys.Kind != SystemKind.Gale)
                    continue;
                // (A gale low is a storm on the map while it blows a gale, or nearly: not while it deepens from nothing or fills away.)
                if (sys.Kind == SystemKind.Gale && a.Point.Vmax < TrackedGaleKn)
                    continue;
                if (a.Point.Lat < Bounds.latMin - 5 || a.Point.Lat > Bounds.latMax + 5 || a.Point.Lon < Bounds.lonMin - 5 || a.Point.Lon > Bounds.lonMax + 5)
                    continue;
                var report = new StormReport
                {
                    Id = sys.Id,
                    Name = sys.Name,
                    Kind = sys.Kind == SystemKind.Tropical && a.Point.Tropical ? StormKind.Tropical : StormKind.Extratropical,
                    Born = sys.Born,
                    Dies = sys.Dies,
                    Now = PointOf(sys, a.Point, utc, 0, s.Climate),
                };
                for (int i = 0; i < sys.Track.Length; i++)
                {
                    DateTime at = sys.Born.AddHours(i * StepHours);
                    if (at >= utc)
                        break;
                    report.AddPast(PointOf(sys, sys.Track[i], at, 0));
                }
                for (int d = 1; d * 24 <= forecastHours; d++)
                {
                    DateTime at = utc.AddHours(24 * d);
                    if (at > sys.Dies)
                        break;
                    report.AddForecast(PointOf(sys, sys.At(at), at, ConeStartNm + ConePerDayNm * d));
                }
                reports.Add(report);
            }
            return reports.OrderByDescending(r => r.Now.WindKn).ToList().AsReadOnly();
        }

        // "Sea of Okhotsk and the Kurils: summer fog" (the overlay's tooltip).
        public string ClimateName(GeoPoint p, DateTime utc) => SnapshotAt(utc).Climate.NameAt(p.Lat, Bounds.Continuous(p.Lon));

        // ---------------------------------------------------------------------------------------------------------------------------
        // Time and the steering flow.

        // The month coordinate of a moment: 0 at mid-January, 1 at mid-February ... 11 at mid-December, fractions between (wrapping).
        public static double MonthCoordinate(DateTime utc)
        {
            int days = DateTime.DaysInMonth(utc.Year, utc.Month);
            return utc.Month - 1 + (utc.Day - 1 + utc.TimeOfDay.TotalDays) / days - 0.5;
        }

        private static double Monthly(double[] a, double mc)
        {
            int i0 = (int)Math.Floor(mc);
            double f = mc - i0;
            i0 = ((i0 % 12) + 12) % 12;
            return a[i0] * (1 - f) + a[(i0 + 1) % 12] * f;
        }

        // The steering flow (kn, east and north) at a latitude: easterlies (9 kn) equatorward of the subtropical ridge, the westerlies
        // poleward of it (the theatre's speed by month), a smooth turn across the ridge (tanh over ~5 degrees), weaker in the high
        // Arctic. What the weather systems and the noise drift with.
        public (double U, double V) Steering(double lat, double mc)
        {
            double t, west;
            if (lat >= 0)
            {
                t = Math.Tanh((lat - Monthly(Theatre.RidgeN, mc)) / 5);
                west = Monthly(Theatre.WesterlyN, mc);
            }
            else
            {
                t = Math.Tanh((Monthly(Theatre.RidgeS, mc) - lat) / 5);
                west = Monthly(Theatre.WesterlyS, mc);
            }
            double u = -9 + (9 + west) * (t + 1) / 2;
            double v = (lat >= 0 ? 1 : -1) * 1.5 * (1 - t * t);
            double polar = 1 - 0.4 * ClimateRegion.Smooth((Math.Abs(lat) - 62) / 12);
            return (u * polar, v);
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // Snapshots: the systems alive at one moment.

        private sealed class Snapshot
        {
            public DateTime Utc;
            public double Hours, Mc;
            public ClimateField Climate;
            public readonly List<Active> Actives = new List<Active>();
            // Its storm reports by forecast length (Storms; locked on the snapshot).
            public readonly Dictionary<int, IReadOnlyList<StormReport>> Storms = new Dictionary<int, IReadOnlyList<StormReport>>();
            public List<int>[] Bins;
            public double BinLat0, BinLon0;
            public int BinCols, BinRows;
        }

        private struct Active
        {
            public WeatherSystem System;
            public TrackPoint Point;
            public double ReachNm;
            // "Typhoon Kit", "Gale 984 hPa" (tracked storms only; once per snapshot).
            public string Label;
        }

        private readonly Dictionary<long, Snapshot> _snapshots = new Dictionary<long, Snapshot>();
        private readonly Queue<long> _snapshotOrder = new Queue<long>();
        private const int SnapshotsKept = 24;

        // A moment the model can work with: one outside 1901-2099 (a test's unset DateTime, 0001-01-01) is taken on the same day of the
        // year in 1901 or 2099 (the systems' births look back days, the seasons a year: DateTime's own range would overflow).
        public static DateTime Sane(DateTime utc) =>
            utc.Year >= 1901 && utc.Year <= 2099 ? utc
            : new DateTime(utc.Year < 1901 ? 1901 : 2099, utc.Month, Math.Min(utc.Day, 28), utc.Hour, utc.Minute, utc.Second, DateTimeKind.Utc);

        private Snapshot SnapshotAt(DateTime utc)
        {
            utc = Sane(utc);
            long key = utc.Ticks;
            lock (_lock)
            {
                if (_snapshots.TryGetValue(key, out Snapshot cached))
                    return cached;
            }
            Snapshot s = Build(utc);
            lock (_lock)
            {
                if (!_snapshots.ContainsKey(key))
                {
                    _snapshots[key] = s;
                    _snapshotOrder.Enqueue(key);
                    while (_snapshotOrder.Count > SnapshotsKept)
                        _snapshots.Remove(_snapshotOrder.Dequeue());
                }
            }
            return s;
        }

        private Snapshot Build(DateTime utc)
        {
            var s = new Snapshot { Utc = utc, Hours = (utc - Epoch).TotalHours, Mc = MonthCoordinate(utc), Climate = new ClimateField(Theatre, utc) };
            int today = (int)Math.Floor(s.Hours / 24);
            var alive = new List<WeatherSystem>();
            for (int day = today - (int)Math.Ceiling(WeatherSystem.MaxLifeHours / 24); day <= today; day++)
                alive.AddRange(DaySystems(day));
            foreach (TropicalBasin basin in Theatre.Basins)
                foreach (int season in SeasonsCovering(basin, utc))
                    alive.AddRange(Season(basin, season));
            foreach (WeatherSystem sys in alive)
            {
                if (utc < sys.Born || utc > sys.Dies)
                    continue;
                TrackPoint p = sys.At(utc);
                bool tracked = sys.Kind == SystemKind.Tropical || sys.Kind == SystemKind.Gale;
                s.Actives.Add(new Active { System = sys, Point = p, ReachNm = sys.ReachNm(p), Label = tracked ? Label(sys, p, s.Climate) : null });
            }
            // Binned by place, each system in every bin its reach touches (a sample loops only its bin's).
            s.BinLat0 = Math.Max(-90, Bounds.latMin - GenesisMarginDeg);
            s.BinLon0 = Bounds.lonMin - GenesisMarginDeg;
            s.BinRows = (int)Math.Ceiling((Math.Min(90, Bounds.latMax + GenesisMarginDeg) - s.BinLat0) / BinDeg);
            s.BinCols = (int)Math.Ceiling((Bounds.lonMax + GenesisMarginDeg - s.BinLon0) / BinDeg);
            s.Bins = new List<int>[s.BinRows * s.BinCols];
            for (int i = 0; i < s.Actives.Count; i++)
            {
                Active a = s.Actives[i];
                double dLat = a.ReachNm / 60, dLon = a.ReachNm / (60 * Math.Max(0.15, Math.Cos(a.Point.Lat * Math.PI / 180)));
                int r0 = Math.Max(0, (int)Math.Floor((a.Point.Lat - dLat - s.BinLat0) / BinDeg)), r1 = Math.Min(s.BinRows - 1, (int)Math.Floor((a.Point.Lat + dLat - s.BinLat0) / BinDeg));
                int c0 = Math.Max(0, (int)Math.Floor((a.Point.Lon - dLon - s.BinLon0) / BinDeg)), c1 = Math.Min(s.BinCols - 1, (int)Math.Floor((a.Point.Lon + dLon - s.BinLon0) / BinDeg));
                for (int r = r0; r <= r1; r++)
                    for (int c = c0; c <= c1; c++)
                        (s.Bins[r * s.BinCols + c] ??= new List<int>()).Add(i);
            }
            return s;
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // Births: each day's lows, highs and gale lows, each basin's season of tropical cyclones.

        private readonly Dictionary<int, List<WeatherSystem>> _days = new Dictionary<int, List<WeatherSystem>>();
        private readonly Dictionary<string, List<WeatherSystem>> _seasons = new Dictionary<string, List<WeatherSystem>>();

        private List<WeatherSystem> DaySystems(int day)
        {
            lock (_lock)
            {
                if (_days.TryGetValue(day, out List<WeatherSystem> cached))
                    return cached;
            }
            var list = new List<WeatherSystem>();
            DateTime noon = Epoch.AddDays(day + 0.5);
            var climate = new ClimateField(Theatre, noon);
            double latMin = Math.Max(-80, Bounds.latMin - GenesisMarginDeg), latMax = Math.Min(85, Bounds.latMax + GenesisMarginDeg);
            double lonMin = Bounds.lonMin - GenesisMarginDeg, lonMax = Bounds.lonMax + GenesisMarginDeg;
            int rows = (int)Math.Ceiling((latMax - latMin) / CellDeg), cols = (int)Math.Ceiling((lonMax - lonMin) / CellDeg);
            for (int i = 0; i < rows; i++)
                for (int j = 0; j < cols; j++)
                {
                    double lat0 = latMin + i * CellDeg, lon0 = lonMin + j * CellDeg;
                    double clat = Math.Min(latMax, lat0 + CellDeg / 2), clon = lon0 + CellDeg / 2;
                    ClimateRow c = climate.At(clat, clon);
                    // (The rates are per 10-degree square at the equator: a square's area shrinks with the cosine of its latitude.)
                    double area = Math.Cos(clat * Math.PI / 180);
                    var draw = new WeatherDraw(WeatherNoise.Hash(_seed, 101, day, i, j));
                    int lows = draw.Poisson(c.Lows * area), highs = draw.Poisson((0.5 * c.Lows + 0.01) * area), gales = draw.Poisson(c.Gales * area);
                    for (int k = 0; k < lows + highs + gales; k++)
                    {
                        SystemKind kind = k < lows ? SystemKind.Low : k < lows + highs ? SystemKind.High : SystemKind.Gale;
                        DateTime born = Epoch.AddDays(day + draw.Next());
                        double lat = lat0 + draw.Next() * CellDeg, lon = lon0 + draw.Next() * CellDeg;
                        if (lat > latMax)
                            continue;
                        list.Add(NewExtratropical(kind, $"{(kind == SystemKind.Gale ? "G" : kind == SystemKind.High ? "H" : "L")}-{day}-{i}-{j}-{k}", born, lat, lon, ref draw));
                    }
                }
            lock (_lock)
            {
                if (!_days.ContainsKey(day))
                {
                    if (_days.Count > 64)
                        foreach (int old in _days.Keys.Where(d => Math.Abs(d - day) > 16).ToList())
                            _days.Remove(old);
                    _days[day] = list;
                }
                return _days[day];
            }
        }

        // The seasons whose storms may be alive at `utc` (born up to MaxLifeHours before it).
        private static IEnumerable<int> SeasonsCovering(TropicalBasin basin, DateTime utc)
        {
            int SeasonOf(DateTime t) => basin.SeasonStart <= 1 ? t.Year : t.Month >= basin.SeasonStart ? t.Year : t.Year - 1;
            int now = SeasonOf(utc), before = SeasonOf(utc.AddHours(-WeatherSystem.MaxLifeHours));
            if (before != now)
                yield return before;
            yield return now;
        }

        private List<WeatherSystem> Season(TropicalBasin basin, int season)
        {
            string key = basin.Id + season;
            lock (_lock)
            {
                if (_seasons.TryGetValue(key, out List<WeatherSystem> cached))
                    return cached;
            }
            var list = new List<WeatherSystem>();
            var start = new DateTime(season, basin.SeasonStart, 1, 0, 0, 0, DateTimeKind.Utc);
            var draw = new WeatherDraw(WeatherNoise.Hash(_seed, 202, basin.Id.Aggregate(5, (h, c) => unchecked(h * 31 + c)), season));
            int nameStart = (int)(WeatherNoise.Hash(_seed, 203, basin.Id.Length, season) % (ulong)basin.Names.Length);
            for (DateTime day = start; day < start.AddYears(1); day = day.AddDays(1))
            {
                int m = day.Month - 1;
                int n = draw.Poisson(basin.Count[m] / DateTime.DaysInMonth(day.Year, day.Month));
                for (int k = 0; k < n; k++)
                {
                    double total = basin.Boxes.Sum(b => b.Weight[m]);
                    double pick = draw.Next() * total;
                    var box = basin.Boxes.Last();
                    foreach (var b in basin.Boxes)
                    {
                        pick -= b.Weight[m];
                        if (pick <= 0)
                        {
                            box = b;
                            break;
                        }
                    }
                    DateTime born = day.AddDays(draw.Next());
                    double lat = draw.Range(box.LatMin, box.LatMax), lon = draw.Range(box.LonMin, box.LonMax);
                    // (The names run on through the list from a point of the game's and the season's own, not from
                    // its first name every season; still in order within a season.)
                    string name = basin.Names[(list.Count + nameStart) % basin.Names.Length];
                    WeatherSystem sys = NewTropical(basin, $"{basin.Id}-{season}-{list.Count + 1}", name, born, lat, lon, ref draw);
                    if (total > 0)
                        list.Add(sys);
                }
            }
            lock (_lock)
            {
                if (_seasons.Count > 12)
                    _seasons.Clear();
                if (!_seasons.ContainsKey(key))
                    _seasons[key] = list;
                return _seasons[key];
            }
        }

        // The tropical cyclones born in a basin's season (tests, the overlay's season summary).
        public IReadOnlyList<WeatherSystem> TropicalSeason(string basinId, int season) =>
            Theatre.Basins.FirstOrDefault(b => b.Id == basinId) is TropicalBasin basin ? Season(basin, season) : new List<WeatherSystem>();

        // A day's newborn lows, highs and gale lows over the genesis area (tests).
        internal IReadOnlyList<WeatherSystem> BornOn(DateTime utc) => DaySystems((int)Math.Floor((utc - Epoch).TotalDays));

        // ---------------------------------------------------------------------------------------------------------------------------
        // A system's life: its track, depth and wind, computed whole at birth.

        // Its strength over its life: from nothing up to its peak at `peak` (a share of its life), then down to nothing (sin² rise, cos² fall).
        private static double Life(double tau, double peak) =>
            tau <= 0 || tau >= 1 ? 0
            : tau < peak ? Math.Pow(Math.Sin(Math.PI / 2 * tau / peak), 2)
            : Math.Pow(Math.Cos(Math.PI / 2 * (tau - peak) / (1 - peak)), 2);

        private WeatherSystem NewExtratropical(SystemKind kind, string id, DateTime born, double lat, double lon, ref WeatherDraw draw)
        {
            // Lows: 3-10 hPa, 220-420 nm, 2-4.5 days; highs: 4-10 hPa, 400-750 nm, 3-6 days, at 60 % of the flow; gale lows (the tracked
            // extratropical storms): 18-40 hPa (most nearer 18), 300-550 nm, 3-7 days, a little faster and poleward as they deepen.
            double life, depth, radius, speed, poleward, peak = draw.Range(0.35, 0.6);
            switch (kind)
            {
                case SystemKind.High:
                    life = draw.Range(72, 144); depth = draw.Range(4, 10); radius = draw.Range(400, 750); speed = 0.6; poleward = 0;
                    break;
                case SystemKind.Gale:
                    double u = draw.Next();
                    life = draw.Range(72, 168); depth = 18 + 22 * u * u; radius = draw.Range(300, 550); speed = draw.Range(0.9, 1.2); poleward = 3;
                    break;
                default:
                    life = draw.Range(48, 108); depth = draw.Range(3, 10); radius = draw.Range(220, 420); speed = draw.Range(0.8, 1.1); poleward = 1;
                    break;
            }
            int steps = (int)Math.Ceiling(life / StepHours);
            var track = new TrackPoint[steps + 1];
            double la = lat, lo = lon, land = 1;
            for (int i = 0; i <= steps; i++)
            {
                double hours = Math.Min(life, i * StepHours);
                double tau = hours / life;
                (double su, double sv) = Steering(la, MonthCoordinate(born.AddHours(hours)));
                double mu = su * speed, mv = sv * speed + (la >= 0 ? poleward : -poleward);
                // (A low crossing land fills: 15 % of its depth each 6 h over the coarse land boxes. Without it the Atlantic's gales ran on
                // at full strength across Europe into the Baltic, the Mediterranean and the Black Sea.)
                if (i > 0 && kind != SystemKind.High && Theatre.IsLand(la, lo))
                    land *= 0.85;
                double dp = depth * Life(tau, peak) * land;
                track[i] = new TrackPoint
                {
                    Lat = la, Lon = lo, Dp = dp, R = radius * (1 + 0.15 * tau), Vmax = (kind == SystemKind.High ? 0.7 : 1.7) * dp,
                    Env = 1, U = mu, V = mv,
                };
                la += mv * StepHours / 60;
                lo += mu * StepHours / (60 * Math.Max(0.15, Math.Cos(la * Math.PI / 180)));
                la = Math.Max(-85, Math.Min(85, la));
            }
            return new WeatherSystem { Id = id, Kind = kind, Born = born, LifeHours = life, Track = track, PeakDepth = depth };
        }

        // A tropical cyclone's strength over its life: up to its peak by `rise` (sin²), a plateau to `plateauEnd` (a slow wobble of 5 %,
        // its highest point at the plateau's middle), then down to nothing (cos²).
        private static double TropicalLife(double tau, double rise, double plateauEnd) =>
            tau <= 0 || tau >= 1 ? 0
            : tau < rise ? 0.95 * Math.Pow(Math.Sin(Math.PI / 2 * tau / rise), 2)
            : tau <= plateauEnd ? 0.95 + 0.05 * Math.Sin(Math.PI * (tau - rise) / Math.Max(1e-9, plateauEnd - rise))
            : 0.95 * Math.Pow(Math.Cos(Math.PI / 2 * (tau - plateauEnd) / (1 - plateauEnd)), 2);

        private WeatherSystem NewTropical(TropicalBasin basin, string id, string name, DateTime born, double lat, double lon, ref WeatherDraw draw)
        {
            // (Rework C1: a lifetime of 3-7 days, intensifying and decaying) Its peak: a typhoon (64-144 kn, most at the low end) for the basin's
            // share, else a tropical storm (35-63 kn); its life 3-7 days; (the sin² curve left too little time near
            // the peak) it intensifies over the first 30-45 % of its life, holds near its peak for 1.5-2.5 days (a plateau, at most to
            // 85 % of its life), then decays (TropicalLife); the latitude it recurves at a few degrees off the basin's for the month
            // (TropicalBasin.Recurve: some run straight west into China, some turn early); its own poleward drift (4-7 kn, the beta drift
            // and the steering's); its radius of greatest wind 20-45 nm (15-35 made a typhoon's storm-force core too small to
            // be met at a place as often as the climatology's typhoon days).
            double life = draw.Range(72, 168), rise = draw.Range(0.3, 0.45);
            double plateauEnd = Math.Min(0.85, rise + draw.Range(36, 60) / life);
            double vPeak = draw.Next() < basin.TyphoonShare ? 64 + 80 * Math.Pow(draw.Next(), 1.6) : draw.Range(35, 63);
            double ridgeOffset = draw.Range(-6, 5), speed = draw.Range(0.8, 1.2), rm0 = draw.Range(20, 45), drift = draw.Range(4, 7);
            int steps = (int)Math.Ceiling(life / StepHours);
            var track = new TrackPoint[steps + 1];
            double la = lat, lo = lon, factor = 1, grow = 1;
            bool tropical = true;
            for (int i = 0; i <= steps; i++)
            {
                double hours = Math.Min(life, i * StepHours);
                double tau = hours / life, mc = MonthCoordinate(born.AddHours(hours));
                if (i > 0)
                {
                    if (Theatre.IsLand(la, lo))
                        factor *= 0.75;
                    bool cold = basin.South ? la < Monthly(basin.CoolLat, mc) : la > Monthly(basin.CoolLat, mc);
                    if (cold)
                    {
                        tropical = false;
                        factor *= 0.88;
                        grow *= 1.08;
                    }
                }
                double f = TropicalLife(tau, rise, plateauEnd);
                double vmax = Math.Max(15, (22 + (vPeak - 22) * f) * factor);
                double rm = rm0 * (1 + 0.5 * (1 - f)) * grow;
                double env = ClimateRegion.Smooth(tau / 0.08) * ClimateRegion.Smooth((1 - tau) / 0.08);
                // Its motion (kn): westward under the ridge, poleward at it, recurving into the westerlies beyond.
                double west = basin.South ? Monthly(Theatre.WesterlyS, mc) : Monthly(Theatre.WesterlyN, mc);
                double ridge = basin.South ? Monthly(basin.Recurve, mc) - ridgeOffset : Monthly(basin.Recurve, mc) + ridgeOffset;
                double t = Math.Tanh((basin.South ? ridge - la : la - ridge) / 4);
                double mu = (-11 + (11 + 1.2 * west) * (t + 1) / 2) * speed;
                double mv = (drift + 4 * (1 - t * t) + (t > 0 ? 3 * t : 0)) * speed * (basin.South ? -1 : 1);
                track[i] = new TrackPoint
                {
                    Lat = la, Lon = lo, Vmax = vmax, R = rm, Outer = Math.Max(180, Math.Min(450, rm * 10)) * grow, Env = env,
                    Dp = Math.Pow(vmax / 6.7, 1 / 0.644), Tropical = tropical, U = mu, V = mv,
                };
                la += mv * StepHours / 60;
                lo += mu * StepHours / (60 * Math.Max(0.15, Math.Cos(la * Math.PI / 180)));
            }
            return new WeatherSystem { Id = id, Name = name, Kind = SystemKind.Tropical, Basin = basin, Born = born, LifeHours = life, Track = track, PeakWind = vPeak };
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // A sample: the climate, the systems near and the noise.

        // The mean moisture the systems add at a place, from the climate's birth rates there (systems drift, so this is only near):
        // the mean count of a kind's centres per nm² is its rate a 10-degree square a day (at the equator's area, a square being
        // 360,000 cos(lat) nm² and the rate scaled by cos(lat)) × its mean life in days / 360,000; times its mean moisture over its
        // life (half its peak's: the sin²/cos² life curve) integrated over its Gaussian (2πσ²). With the draws of NewExtratropical:
        // lows 3.25 d × 0.325 × 2π(1.1 × 344 nm)² → 2.63 a unit of rate, gales 5 d × 0.84 × 2π(1.1 × 457)² → 18.5, highs (rate
        // half the lows' + 0.01) 4.5 d × 0.233 × 2π(618)² → 7.0. Taken at half: the systems drift on from where they are born (a gale
        // born off Newfoundland rains on Iceland), and the full figure dried the storm tracks a third below the table (measured).
        private static double MoistureBias(in ClimateRow c) => 0.5 * (2.63 * c.Lows + 18.5 * c.Gales - 7.0 * (0.5 * c.Lows + 0.01));

        // What a latitude's samples share at a moment: the steering, the noise's layers, the regions over it.
        private struct RowContext
        {
            public double Lat, CosLat;
            public WeatherNoise.FlowRow Flow;
            public ClimateField.LatRow Climate;
        }

        private RowContext ContextOf(Snapshot s, double lat)
        {
            (double su, double sv) = Steering(lat, s.Mc);
            return new RowContext
            {
                Lat = lat,
                CosLat = Math.Cos(lat * Math.PI / 180),
                Flow = WeatherNoise.RowOf(_seed, lat, s.Hours, su, sv),
                Climate = s.Climate.RowOf(lat),
            };
        }

        private WeatherSample Compose(Snapshot s, in RowContext ctx, double lon)
        {
            double lat = ctx.Lat;
            ClimateRow c = s.Climate.At(ctx.Climate, lon, out _);
            Span<double> z = stackalloc double[WeatherNoise.Fields];
            WeatherNoise.Flow(ctx.Flow, lon, _lonCentre, z);

            // The systems' own wind, pressure and moisture.
            double wu = 0, wv = 0, dp = 0, moist = 0, thunder = 0;
            bool typhoon = false;
            double typhoonWind = 0, typhoonNm = 0;
            WeatherSystem typhoonSystem = null;
            string typhoonLabel = null;
            WeatherSystem nearest = null;
            string nearestLabel = null;
            double nearestNm = double.MaxValue;
            double cosLat = ctx.CosLat;
            List<int> bin = null;
            int br = (int)Math.Floor((lat - s.BinLat0) / BinDeg), bc = (int)Math.Floor((lon - s.BinLon0) / BinDeg);
            bool inBins = br >= 0 && br < s.BinRows && bc >= 0 && bc < s.BinCols;
            if (inBins)
                bin = s.Bins[br * s.BinCols + bc];
            int count = inBins ? bin?.Count ?? 0 : s.Actives.Count;
            for (int n = 0; n < count; n++)
            {
                Active a = s.Actives[inBins ? bin[n] : n];
                TrackPoint p = a.Point;
                double dx = (lon - p.Lon) * 60 * cosLat, dy = (lat - p.Lat) * 60;
                if (dy >= a.ReachNm || dy <= -a.ReachNm)
                    continue;
                double r = Math.Sqrt(dx * dx + dy * dy);
                if (r >= a.ReachNm)
                    continue;
                double rx = r > 1e-6 ? dx / r : 0, ry = r > 1e-6 ? dy / r : 0;
                // Cyclonic: anticlockwise in the north, clockwise in the south.
                double sign = p.Lat >= 0 ? 1 : -1;
                double tx = -ry * sign, ty = rx * sign;
                WeatherSystem sys = a.System;
                double vt, inflow, local;
                switch (sys.Kind)
                {
                    case SystemKind.Tropical:
                    {
                        double outer = p.Outer;
                        double prof = r < p.R ? r / p.R : Math.Pow(p.R / r, ProfileExponent);
                        double taper = 1 - ClimateRegion.Smooth((r - 0.6 * outer) / (0.4 * outer));
                        vt = p.Vmax * prof * taper * p.Env;
                        inflow = 20;
                        dp -= p.Dp * (1 - Math.Exp(-p.R / Math.Max(r, 1))) * taper * p.Env;
                        double core = Math.Exp(-Math.Pow(r / (0.45 * outer), 2)) * p.Env;
                        moist += 3.2 * core;
                        thunder += 0.6 * core;
                        // (The storm's motion adds to its wind on the side where they align.)
                        wu += 0.5 * p.U * vt / Math.Max(1, p.Vmax);
                        wv += 0.5 * p.V * vt / Math.Max(1, p.Vmax);
                        local = vt;
                        if (p.Tropical && p.Vmax >= TyphoonKn && local >= TyphoonLocalKn && local > typhoonWind)
                        {
                            // (The storm named in the battle is the cyclone that makes it a typhoon, never a
                            // nearer gale low.)
                            typhoon = true;
                            typhoonWind = local;
                            typhoonSystem = sys;
                            typhoonLabel = a.Label;
                            typhoonNm = r;
                        }
                        if (r < 0.8 * outer && r < nearestNm)
                        {
                            nearest = sys;
                            nearestLabel = a.Label;
                            nearestNm = r;
                        }
                        break;
                    }
                    default:
                    {
                        double x = r / p.R;
                        double taper = 1 - ClimateRegion.Smooth(x - 2);
                        double g = Math.Exp(-x * x / 2);
                        vt = p.Vmax * x * Math.Exp(0.5 * (1 - x * x)) * taper;
                        if (sys.Kind == SystemKind.High)
                        {
                            dp += p.Dp * g * taper;
                            moist -= p.Dp / 15 * g * taper;
                            vt = -vt;
                            inflow = -15;
                        }
                        else
                        {
                            dp -= p.Dp * g * taper;
                            double gm = Math.Exp(-x * x / (2 * 1.21));
                            moist += p.Dp / (sys.Kind == SystemKind.Gale ? 15 : 10) * gm * taper;
                            inflow = 20;
                            if (sys.Kind == SystemKind.Gale && x < 2 && r < nearestNm && nearest?.Kind != SystemKind.Tropical)
                            {
                                nearest = sys;
                                nearestLabel = a.Label;
                                nearestNm = r;
                            }
                        }
                        break;
                    }
                }
                double ca = Math.Cos(inflow * Math.PI / 180), sa = Math.Sin(inflow * Math.PI / 180);
                // Tangential, turned inward (lows) or outward (highs: vt < 0 turns the tangent round, inflow < 0 the radial part).
                wu += vt * ca * tx - Math.Abs(vt) * sa * rx;
                wv += vt * ca * ty - Math.Abs(vt) * sa * ry;
            }

            double windU = c.U + c.Var * z[WeatherNoise.WindEast] + wu, windV = c.V + c.Var * z[WeatherNoise.WindNorth] + wv;
            double speed = Math.Sqrt(windU * windU + windV * windV);
            double from = (Math.Atan2(-windU, -windV) * 180 / Math.PI + 360) % 360;
            int knots = (int)Math.Round(speed);

            // Rain or snow: the climate's chance, raised near lows and storms and lowered under highs (a logit shift), against the
            // moisture noise; thunder from the climate's share (more in a tropical cyclone's core); snow by the cold noise.
            double pr = Math.Max(0.001, Math.Min(0.999, c.Rain));
            // (Centred on the moisture the climate's lows, gales and highs bring there on average, MoistureBias: the long-run chance
            // stays near the table's, wetter under a low, drier under a high.)
            moist -= MoistureBias(c);
            double logit = Math.Log(pr / (1 - pr)) + 1.3 * moist;
            double pRain = 1 / (1 + Math.Exp(-logit));
            double uMoist = WeatherNoise.Phi(z[WeatherNoise.Moisture]);
            bool precip = uMoist > 1 - pRain;
            double uFt = WeatherNoise.Phi(z[WeatherNoise.FogThunder]);
            bool snow = precip && WeatherNoise.Phi(z[WeatherNoise.Cold]) < c.Snow;
            bool thunderstorm = precip && !snow && uFt < Math.Min(0.95, c.Thunder + thunder);
            bool heavy = precip && (uMoist > 1 - pRain / 3 || thunderstorm);
            // Fog: only without rain, in light winds (all of the chance up to 12 kn, none at 24 kn); the table's chance is of all moments,
            // so it is raised by the dry share.
            double gw = speed <= 12 ? 1 : speed >= 24 ? 0 : (24 - speed) / 12;
            double pFog = Math.Min(0.95, c.Fog / (1 - Math.Min(0.9, c.Rain)) * gw);
            bool fog = !precip && uFt > 1 - pFog;

            double cover = Math.Max(0, Math.Min(0.999, c.Cloud + 0.25 * z[WeatherNoise.Moisture] + 0.1 * moist));
            int cloud = Math.Min(7, (int)(cover * 8));
            if (precip)
                cloud = Math.Max(cloud, 6);
            if (thunderstorm || fog || typhoon || precip && cover > 0.85)
                cloud = 7;

            var sample = new WeatherSample
            {
                Point = new GeoPoint(lat, lon),
                Utc = s.Utc,
                WindU = windU,
                WindV = windV,
                WindKnots = speed,
                WindFromDeg = from,
                SeaState = Weather.SeaState(knots),
                Cloud = cover,
                CloudIndex = cloud,
                Rain = precip && !snow,
                Snow = snow,
                Thunderstorm = thunderstorm,
                HeavyRain = heavy,
                Fog = fog,
                Typhoon = typhoon,
                RainChance = pRain,
                FogChance = precip ? 0 : pFog,
                PressureHpa = c.Slp + dp - 2.0 * z[WeatherNoise.Moisture],
            };
            if (typhoonSystem != null)
            {
                sample.StormId = typhoonSystem.Id;
                sample.StormLabel = typhoonLabel;
                sample.StormDistanceNm = typhoonNm;
            }
            else if (nearest != null)
            {
                sample.StormId = nearest.Id;
                sample.StormLabel = nearestLabel;
                sample.StormDistanceNm = nearestNm;
            }
            return sample;
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // Storm words.

        // "Typhoon (category 3)", "Tropical storm", "Super typhoon", "Gale", "Storm", "Hurricane-force low", "Post-tropical storm".
        public static string Category(WeatherSystem sys, TrackPoint p)
        {
            double v = p.Vmax;
            if (sys.Kind == SystemKind.Tropical && p.Tropical)
            {
                if (v < GaleKn)
                    return "Tropical depression";
                if (v < TyphoonKn)
                    return "Tropical storm";
                int cat = v < 83 ? 1 : v < 96 ? 2 : v < 113 ? 3 : v < 137 ? 4 : 5;
                string word = sys.Basin?.Word ?? "Typhoon";
                return word == "Typhoon" && v >= 130 ? $"Super typhoon (category {cat})" : $"{word} (category {cat})";
            }
            if (sys.Kind == SystemKind.Tropical)
                return v < GaleKn ? "Post-tropical low" : "Post-tropical storm";
            return v < GaleKn ? "Low" : v < StormKn ? "Gale" : v < TyphoonKn ? "Storm" : "Hurricane-force low";
        }

        // "Typhoon Kit", "Tropical storm Kit", "Gale 984 hPa".
        public static string Label(WeatherSystem sys, TrackPoint p, ClimateField climate)
        {
            string category = Category(sys, p);
            int paren = category.IndexOf(" (", StringComparison.Ordinal);
            string head = paren > 0 ? category.Substring(0, paren) : category;
            return sys.Name != null ? $"{head} {sys.Name}" : $"{head} {CentralPressure(sys, p, climate):0} hPa";
        }

        // The pressure at its centre: the climate's there (at that moment) less its depth.
        public static double CentralPressure(WeatherSystem sys, TrackPoint p, ClimateField climate)
        {
            double env = climate.At(p.Lat, p.Lon).Slp;
            return sys.Kind == SystemKind.Tropical ? Math.Min(env, 1010) - p.Dp * p.Env : env - p.Dp;
        }

        // The radius of its own gale-force wind (nm; 0: none).
        public static double GaleRadiusNm(WeatherSystem sys, TrackPoint p)
        {
            if (sys.Kind == SystemKind.High)
                return 0;
            if (sys.Kind == SystemKind.Tropical)
            {
                double v = p.Vmax * p.Env;
                return v < GaleKn ? 0 : Math.Min(0.8 * p.Outer, p.R * Math.Pow(v / GaleKn, 1 / ProfileExponent));
            }
            if (p.Vmax < GaleKn)
                return 0;
            // x e^{(1 - x²)/2} = GaleKn / Vmax, the outer root (x > 1), by bisection.
            double target = GaleKn / p.Vmax, lo = 1, hi = 3;
            for (int i = 0; i < 30; i++)
            {
                double mid = (lo + hi) / 2;
                if (mid * Math.Exp(0.5 * (1 - mid * mid)) > target)
                    lo = mid;
                else
                    hi = mid;
            }
            return lo * p.R;
        }

        private StormPoint PointOf(WeatherSystem sys, TrackPoint p, DateTime at, double cone) => PointOf(sys, p, at, cone, new ClimateField(Theatre, at));

        private static StormPoint PointOf(WeatherSystem sys, TrackPoint p, DateTime at, double cone, ClimateField climate) => new StormPoint
        {
            Utc = at,
            Point = new GeoPoint(p.Lat, p.Lon),
            WindKn = Math.Round(sys.Kind == SystemKind.Tropical ? p.Vmax * Math.Max(p.Env, 0.5) : p.Vmax),
            PressureHpa = Math.Round(CentralPressure(sys, p, climate)),
            Category = Category(sys, p),
            Label = Label(sys, p, climate),
            GaleRadiusNm = Math.Round(GaleRadiusNm(sys, p)),
            ConeNm = cone,
        };
    }

    // ---------------------------------------------------------------------------------------------------------------------------------
    // The model's types.

    internal enum SystemKind
    {
        Low,
        High,
        Gale,
        Tropical,
    }

    internal enum StormKind
    {
        Tropical,
        Extratropical,
    }

    // A point on a system's track (every 6 h): where, its strength (Vmax kn; Dp hPa: a low's depth, a high's rise, a tropical cyclone's
    // pressure fall), its size (R: a low's radius of greatest wind, a tropical cyclone's eye wall; Outer: a tropical cyclone's reach),
    // its fade in and out (Env, tropical), whether still tropical, and its motion (kn east and north).
    internal struct TrackPoint
    {
        public double Lat, Lon, Vmax, Dp, R, Outer, Env, U, V;
        public bool Tropical;

        public static TrackPoint Lerp(in TrackPoint a, in TrackPoint b, double f) => new TrackPoint
        {
            Lat = a.Lat + (b.Lat - a.Lat) * f, Lon = a.Lon + (b.Lon - a.Lon) * f, Vmax = a.Vmax + (b.Vmax - a.Vmax) * f, Dp = a.Dp + (b.Dp - a.Dp) * f,
            R = a.R + (b.R - a.R) * f, Outer = a.Outer + (b.Outer - a.Outer) * f, Env = a.Env + (b.Env - a.Env) * f, U = a.U + (b.U - a.U) * f,
            V = a.V + (b.V - a.V) * f, Tropical = f < 0.5 ? a.Tropical : b.Tropical,
        };
    }

    internal sealed class WeatherSystem
    {
        public const double MaxLifeHours = 168;

        public string Id, Name;
        public SystemKind Kind;
        public TropicalBasin Basin;
        public DateTime Born;
        public double LifeHours;
        public TrackPoint[] Track;
        // Its peak: a tropical cyclone's wind (kn), a low's or a high's depth (hPa).
        public double PeakWind, PeakDepth;

        public DateTime Dies => Born.AddHours(LifeHours);

        // Where and how strong at a moment of its life (between its 6-hourly points, linearly).
        public TrackPoint At(DateTime utc)
        {
            double h = Math.Max(0, Math.Min(LifeHours, (utc - Born).TotalHours));
            double x = h / WeatherModel.StepHours;
            int i = Math.Min(Track.Length - 1, (int)Math.Floor(x));
            if (i >= Track.Length - 1)
                return Track[Track.Length - 1];
            // (The last step is shorter when the life isn't a whole number of steps.)
            double stepEnd = Math.Min(LifeHours, (i + 1) * WeatherModel.StepHours);
            double f = (h - i * WeatherModel.StepHours) / Math.Max(1e-9, stepEnd - i * WeatherModel.StepHours);
            return TrackPoint.Lerp(Track[i], Track[i + 1], Math.Max(0, Math.Min(1, f)));
        }

        // How far its effects reach (nm).
        public double ReachNm(in TrackPoint p) => Kind == SystemKind.Tropical ? p.Outer : 3 * p.R;
    }

    // The weather at a place and moment (WeatherModel.At). The battle's terms come from it (ToBattle); the overlay (C2) shades its
    // layers from it: wind (speed, direction: WindFromDeg, blowing toward WindU/WindV), sea state, cloud, rain/snow/thunder (and
    // RainChance, the local chance, for soft edges), fog (FogChance), pressure (isobars), the storm whose area it is in.
    internal struct WeatherSample
    {
        public GeoPoint Point;
        public DateTime Utc;
        public double WindKnots, WindFromDeg, WindU, WindV;
        public int SeaState;
        public double Cloud;
        public int CloudIndex;
        public bool Rain, Snow, Thunderstorm, HeavyRain, Fog, Typhoon;
        public double RainChance, FogChance;
        public double PressureHpa;
        // The tracked storm (tropical cyclone or gale low) whose area the place is in, if any: its id (StormReport.Id), "Typhoon Kit",
        // and how far its centre is.
        public string StormId, StormLabel;
        public double StormDistanceNm;

        public string Clouds => BattleWeather.CloudCovers[CloudIndex];
        public bool Precipitation => Rain || Snow;

        private static readonly string[] Points = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };

        public static string PointOf(double fromDeg) => Points[(int)Math.Round(((fromDeg % 360) + 360) % 360 / 45) % 8];

        public BattleWeather ToBattle()
        {
            int knots = (int)Math.Round(WindKnots);
            return new BattleWeather
            {
                SeaState = Weather.SeaState(knots),
                WindFrom = PointOf(WindFromDeg),
                WindKnots = knots,
                Clouds = Clouds,
                Rain = Rain,
                Snow = Snow,
                Fog = Fog,
                Thunderstorm = Thunderstorm,
                Typhoon = Typhoon,
                Storm = Typhoon ? StormLabel : null,
            };
        }
    }

    // The overlay's grid of samples (WeatherModel.Grid).
    internal sealed class WeatherGrid
    {
        // What a grid was asked for (the cache's key: compared by value, nothing allocated).
        internal readonly struct GridKey : IEquatable<GridKey>
        {
            public readonly double LatMin, LatMax, LonMin, LonMax, Step;
            public readonly long Ticks;

            public GridKey(double latMin, double latMax, double lonMin, double lonMax, double step, long ticks)
            {
                LatMin = latMin;
                LatMax = latMax;
                LonMin = lonMin;
                LonMax = lonMax;
                Step = step;
                Ticks = ticks;
            }

            public bool Equals(GridKey o) =>
                LatMin == o.LatMin && LatMax == o.LatMax && LonMin == o.LonMin && LonMax == o.LonMax && Step == o.Step && Ticks == o.Ticks;
        }

        public readonly GridKey Key;
        public readonly double LatMin, LonMin, StepDeg;
        public readonly int Rows, Cols;
        public readonly DateTime Utc;
        public readonly WeatherSample[] Samples;

        public WeatherGrid(GridKey key, double latMin, double lonMin, double stepDeg, int rows, int cols, DateTime utc)
        {
            Key = key;
            LatMin = latMin;
            LonMin = lonMin;
            StepDeg = stepDeg;
            Rows = rows;
            Cols = cols;
            Utc = utc;
            Samples = new WeatherSample[rows * cols];
        }

        public ref WeatherSample At(int row, int col) => ref Samples[row * Cols + col];
    }

    // A point of a storm's track or forecast.
    internal sealed class StormPoint
    {
        public DateTime Utc;
        public GeoPoint Point;
        public double WindKn, PressureHpa, GaleRadiusNm;
        public string Category, Label;
        // The forecast cone's radius there (0 on the past track and now).
        public double ConeNm;
    }

    // A tracked storm at a moment (WeatherModel.Storms): C2's storm cards and tracks, C3's warnings.
    internal sealed class StormReport
    {
        public string Id, Name;
        public StormKind Kind;
        public DateTime Born, Dies;
        public StormPoint Now;
        // (C1) Read-only to the callers: a report is cached with its moment's snapshot and shared by every caller
        // (C2's panel and map, each frame), so only the model fills it (AddPast/AddForecast, while building it).
        public IReadOnlyList<StormPoint> Past => _past;
        public IReadOnlyList<StormPoint> Forecast => _forecast;
        private readonly List<StormPoint> _past = new List<StormPoint>();
        private readonly List<StormPoint> _forecast = new List<StormPoint>();

        internal void AddPast(StormPoint p) => _past.Add(p);
        internal void AddForecast(StormPoint p) => _forecast.Add(p);
    }
}
