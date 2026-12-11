using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework C1: a climatology per theatre) The weather model's climatology: what the weather is like on average, by place and
    // month, which the moving field (WeatherModel) is held to. Data in code, not a JSON file (a choice, rework C1): the tables are the
    // model's own constants, tuned together with its rules and its tests (WeatherModelTests measure them), compiled into Core without a
    // data file to find, load and validate; the campaigns only name their theatre (campaign.json "weather", CampaignDefinition.weather).
    //
    // A theatre is a set of regions, each a lat/lon box with soft edges (`Feather` degrees wide) and a `Priority` (a small sea inside a
    // large one wins where they overlap), and one row of values per month (taken at mid-month; the days between are interpolated, so
    // the seasons turn smoothly). A place's climate is the weighted mean of the regions over it (ClimateField.At): no seams at region
    // edges. The values, per month:
    // - From / Kn: the prevailing wind, where it blows from (degrees) and its steady part (kn) (the monsoon, the trades, the westerlies);
    //   the day's wind adds the moving weather systems and a random part of `Var` kn each way (WeatherModel);
    // - Rain: the chance of precipitation at a moment (rain or snow), Thunder: the share of it that is thunderstorms, Snow: the share
    //   that falls as snow, Fog: the chance of fog when it isn't raining and the wind is light (12 kn or less; none above 24 kn);
    // - Cloud: the mean cloud cover (0-1), Slp: the mean sea-level pressure (hPa: the Aleutian and Iceland lows, the Siberian and
    //   Azores highs, for the overlay's isobars);
    // - Lows / Gales: how many weak lows and how many gale lows (the tracked extratropical storms) form a day in a 10-degree square.
    // Tropical cyclones form in each theatre's basins (TropicalBasin): a season's count by month, genesis boxes, names.
    // Sources: the usual pilot-chart and atlas climatology of the regions (rounded, as the old Sim/Weather table was), with the
    // list of rework C: NE winter monsoon, SW summer monsoon, Meiyu/Baiu, Okhotsk/Kuril summer fog, Yellow Sea spring
    // fog, typhoons Jul-Oct with recurving tracks, the equator, the southern trades, Roaring Forties and cyclones Nov-Apr, the central
    // Pacific trades; for Hold the Gap the North Atlantic westerlies and depressions tracking NE past Iceland, Grand Banks and Barents
    // summer fog, calmer summer seas in the GIUK gap, gales from September, the Norwegian Sea and the Arctic, the Mediterranean
    // (meltemi, mistral, winter lows), the Black Sea and the Baltic.
    internal sealed class ClimateRegion
    {
        public readonly string Name;
        public readonly double LatMin, LatMax, LonMin, LonMax, Feather, Priority;
        public double[] From, Kn, Var, Rain, Thunder, Snow, Fog, Cloud, Slp, Lows, Gales;
        // What the season is called there, for the overlay's tooltips: (first month, last month, name), months 1-12, wrapping (11, 3).
        public (int First, int Last, string Name)[] Regimes = Array.Empty<(int, int, string)>();

        private double[] _u, _v;

        public ClimateRegion(string name, double latMin, double latMax, double lonMin, double lonMax, double feather, double priority)
        {
            Name = name;
            LatMin = latMin;
            LatMax = latMax;
            LonMin = lonMin;
            LonMax = lonMax;
            Feather = feather;
            Priority = priority;
        }

        // The regime of a month (1-12), else the region's own name.
        public string RegimeOf(int month)
        {
            foreach (var r in Regimes)
                if (r.First <= r.Last ? month >= r.First && month <= r.Last : month >= r.First || month <= r.Last)
                    return r.Name;
            return null;
        }

        // Its weight at a place: 1 well inside, 0 outside, a smoothstep over `Feather` degrees across each edge, times its priority.
        public double Weight(double lat, double lon) => LatWeight(lat) * LonWeight(lon);

        public double LatWeight(double lat) => Priority * Edge(lat, LatMin, LatMax, Feather);

        public double LonWeight(double lon) => Edge(lon, LonMin, LonMax, Feather);

        private static double Edge(double v, double min, double max, double feather)
        {
            if (feather <= 0)
                return v >= min && v <= max ? 1 : 0;
            double h = feather / 2;
            if (v <= min - h || v >= max + h)
                return 0;
            return Smooth((v - (min - h)) / feather) * Smooth((max + h - v) / feather);
        }

        internal static double Smooth(double x) => x <= 0 ? 0 : x >= 1 ? 1 : x * x * (3 - 2 * x);

        // The row at a month coordinate (WeatherModel.MonthCoordinate: 0 = mid-January ... 11 = mid-December, fractions between).
        public ClimateRow RowAt(double monthCoordinate)
        {
            int i0 = (int)Math.Floor(monthCoordinate);
            double f = monthCoordinate - i0;
            i0 = ((i0 % 12) + 12) % 12;
            int i1 = (i0 + 1) % 12;
            double L(double[] a) => a[i0] * (1 - f) + a[i1] * f;
            return new ClimateRow
            {
                U = L(_u), V = L(_v), Var = L(Var), Rain = L(Rain), Thunder = L(Thunder), Snow = L(Snow), Fog = L(Fog), Cloud = L(Cloud),
                Slp = L(Slp), Lows = L(Lows), Gales = L(Gales),
            };
        }

        internal void Check()
        {
            foreach (var (label, a) in new[] { ("From", From), ("Kn", Kn), ("Var", Var), ("Rain", Rain), ("Thunder", Thunder), ("Snow", Snow), ("Fog", Fog), ("Cloud", Cloud), ("Slp", Slp), ("Lows", Lows), ("Gales", Gales) })
                if (a == null || a.Length != 12)
                    throw new InvalidOperationException($"Weather region {Name}: {label} needs 12 months.");
            // (Worked out here, once, when the theatre's static tables are built, not lazily in RowAt, which the
            // overlay's grid rows call from several threads.) The wind blows FROM `From`: the vector it blows toward, east and north.
            var u = new double[12];
            var v = new double[12];
            for (int m = 0; m < 12; m++)
            {
                double d = From[m] * Math.PI / 180;
                u[m] = -Kn[m] * Math.Sin(d);
                v[m] = -Kn[m] * Math.Cos(d);
            }
            _u = u;
            _v = v;
        }
    }

    // A place's climate at a moment (ClimateRegion.RowAt, blended by ClimateField.At).
    internal struct ClimateRow
    {
        public double U, V, Var, Rain, Thunder, Snow, Fog, Cloud, Slp, Lows, Gales;

        public void Add(in ClimateRow r, double w)
        {
            U += r.U * w; V += r.V * w; Var += r.Var * w; Rain += r.Rain * w; Thunder += r.Thunder * w; Snow += r.Snow * w; Fog += r.Fog * w;
            Cloud += r.Cloud * w; Slp += r.Slp * w; Lows += r.Lows * w; Gales += r.Gales * w;
        }

        public void Scale(double k)
        {
            U *= k; V *= k; Var *= k; Rain *= k; Thunder *= k; Snow *= k; Fog *= k; Cloud *= k; Slp *= k; Lows *= k; Gales *= k;
        }
    }

    // The climate of a theatre at one moment: each region's row interpolated to the date once (WeatherModel's snapshot), then blended
    // per place.
    internal sealed class ClimateField
    {
        private readonly WeatherTheatre _theatre;
        private readonly ClimateRow[] _rows;
        private readonly ClimateRow _fallback;
        public readonly int Month;

        public ClimateField(WeatherTheatre theatre, DateTime utc)
        {
            _theatre = theatre;
            double mc = WeatherModel.MonthCoordinate(utc);
            _rows = theatre.Regions.Select(r => r.RowAt(mc)).ToArray();
            _fallback = theatre.Fallback.RowAt(mc);
            Month = utc.Month;
        }

        // The regions over a latitude and their weight there (a grid row works it out once).
        internal struct LatRow
        {
            public int[] Index;
            public double[] Weight;
            public int Count;
        }

        internal LatRow RowOf(double lat)
        {
            ClimateRegion[] regions = _theatre.Regions;
            var row = new LatRow { Index = new int[regions.Length], Weight = new double[regions.Length] };
            for (int i = 0; i < regions.Length; i++)
            {
                double w = regions[i].LatWeight(lat);
                if (w <= 0)
                    continue;
                row.Index[row.Count] = i;
                row.Weight[row.Count++] = w;
            }
            return row;
        }

        public ClimateRow At(double lat, double lon, out int dominant) => At(RowOf(lat), lon, out dominant);

        // The blended row at a place; `dominant` the region weighing most there (-1: none, the theatre's fallback).
        internal ClimateRow At(in LatRow latRow, double lon, out int dominant)
        {
            var sum = new ClimateRow();
            double total = 0, best = 0;
            dominant = -1;
            ClimateRegion[] regions = _theatre.Regions;
            for (int n = 0; n < latRow.Count; n++)
            {
                int i = latRow.Index[n];
                double w = latRow.Weight[n] * regions[i].LonWeight(lon);
                if (w <= 0)
                    continue;
                sum.Add(_rows[i], w);
                total += w;
                if (w > best)
                {
                    best = w;
                    dominant = i;
                }
            }
            // (The fallback weighs little everywhere: it fills only the gaps between regions, e.g. far inland.)
            const double fallbackWeight = 0.02;
            sum.Add(_fallback, fallbackWeight);
            total += fallbackWeight;
            sum.Scale(1 / total);
            return sum;
        }

        public ClimateRow At(double lat, double lon) => At(lat, lon, out _);

        // "Sea of Japan: NW winter monsoon" (the overlay's tooltip): the dominant region and its season's name.
        public string NameAt(double lat, double lon)
        {
            At(lat, lon, out int dominant);
            if (dominant < 0)
                return _theatre.Name;
            ClimateRegion r = _theatre.Regions[dominant];
            string regime = r.RegimeOf(Month);
            return regime == null ? r.Name : $"{r.Name}: {regime}";
        }
    }

    // Where a theatre's tropical cyclones form (rework C1: typhoons Jul-Oct 10-35 N with recurving tracks, the southern
    // cyclones Nov-Apr): the mean count a month, genesis boxes weighted by month, where they turn extratropical (`CoolLat`, by month),
    // the share that reach typhoon strength, and the names given in order through the season.
    internal sealed class TropicalBasin
    {
        public string Id, Word;
        public bool South;
        // The month a season starts (1, or 7 in the southern hemisphere: a season runs July to June).
        public int SeasonStart = 1;
        public double[] Count;
        public (double LatMin, double LatMax, double LonMin, double LonMax, double[] Weight)[] Boxes;
        public double[] CoolLat;
        // The latitude its cyclones recurve at, by month (the western end of the subtropical ridge: lower in spring and late autumn).
        public double[] Recurve;
        public double TyphoonShare = 0.6;
        public string[] Names;
    }

    internal sealed class WeatherTheatre
    {
        public string Id, Name;
        public ClimateRegion[] Regions;
        public ClimateRegion Fallback;
        // The steering of the weather systems (WeatherModel.Steering): the subtropical ridge's latitude by month in each hemisphere
        // (easterlies equatorward of it, westerlies poleward), and the westerlies' speed (kn) by month.
        public double[] RidgeN, WesterlyN, RidgeS, WesterlyS;
        public TropicalBasin[] Basins;
        // Coarse land boxes (latMin, latMax, lonMin, lonMax), only for the systems' decay over land (WeatherModel: the mainland of Asia,
        // Korea, Luzon, Taiwan, Australia, Borneo; North America, Iberia, France, Britain, Scandinavia, central and eastern Europe,
        // Anatolia, North Africa). Not a coastline: nothing else reads it.
        public (double LatMin, double LatMax, double LonMin, double LonMax)[] Land;
        public GeoBounds DefaultBounds;

        public bool IsLand(double lat, double lon)
        {
            foreach (var b in Land)
                if (lat >= b.LatMin && lat <= b.LatMax && lon >= b.LonMin && lon <= b.LonMax)
                    return true;
            return false;
        }

        public const string PacificId = "pacific", AtlanticId = "atlantic";
        public static readonly string[] Ids = { PacificId, AtlanticId };

        public static WeatherTheatre ById(string id) =>
            string.Equals(id?.Trim(), AtlanticId, StringComparison.OrdinalIgnoreCase) ? Atlantic
            : string.Equals(id?.Trim(), PacificId, StringComparison.OrdinalIgnoreCase) ? Pacific
            : null;

        // (Rework C1) A campaign's theatre: campaign.json "weather" (validated at load), else from its bounds: a theatre centred west of
        // 60 E and east of 100 W is the Atlantic's (Hold the Gap: -80..45), else the Pacific's (90..210).
        public static WeatherTheatre Of(CampaignDefinition definition)
        {
            if (definition?.weather is string id && ById(id) is WeatherTheatre named)
                return named;
            GeoBounds b = definition?.bounds;
            if (b == null)
                return Pacific;
            double middle = (b.lonMin + b.lonMax) / 2;
            return middle > -100 && middle < 60 ? Atlantic : Pacific;
        }

        private static double[] M(params double[] v) => v;
        private static double[] All(double v) => Enumerable.Repeat(v, 12).ToArray();

        private static ClimateRegion Checked(ClimateRegion r)
        {
            r.Check();
            return r;
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // The Pacific (Island by Island, Red Tide: bounds -47..62 N, 90..210 E, longitudes continuous past 180).
        public static readonly WeatherTheatre Pacific = new WeatherTheatre
        {
            Id = PacificId,
            Name = "Western Pacific",
            DefaultBounds = new GeoBounds { latMin = -47, latMax = 62, lonMin = 90, lonMax = 210 },
            //                Jan  Feb  Mar  Apr  May  Jun  Jul  Aug  Sep  Oct  Nov  Dec
            RidgeN = M(18, 18, 20, 23, 26, 29, 32, 33, 30, 26, 22, 19),
            WesterlyN = M(25, 25, 23, 20, 17, 14, 12, 12, 15, 19, 22, 25),
            RidgeS = M(-32, -32, -31, -29, -27, -26, -25, -26, -27, -29, -30, -31),
            WesterlyS = M(20, 20, 21, 22, 24, 25, 25, 25, 24, 22, 21, 20),
            Fallback = Checked(new ClimateRegion("Western Pacific", -90, 90, 0, 360, 0, 1)
            {
                From = All(270), Kn = All(4), Var = All(8), Rain = All(0.25), Thunder = All(0.1), Snow = All(0.1), Fog = All(0.03), Cloud = All(0.6),
                Slp = All(1013), Lows = All(0.08), Gales = All(0.01),
            }),
            Regions = new[]
            {
                Checked(new ClimateRegion("North Pacific", 35, 65, 140, 225, 6, 1)
                {
                    From =    M(280, 280, 270, 260, 250, 230, 220, 240, 260, 270, 280, 280),
                    Kn =      M(14, 14, 12, 9, 8, 9, 9, 9, 9, 10, 13, 14),
                    Var =     M(6, 6, 5, 5, 6, 7, 8, 8, 7, 6, 6, 6),
                    Rain =    M(.35, .33, .30, .25, .22, .20, .20, .22, .28, .32, .35, .36),
                    Thunder = M(.03, .03, .03, .03, .04, .05, .05, .05, .04, .03, .03, .03),
                    Snow =    M(.35, .35, .25, .08, 0, 0, 0, 0, 0, .03, .15, .30),
                    Fog =     M(.03, .03, .05, .10, .20, .30, .35, .30, .15, .06, .03, .03),
                    Cloud =   M(.80, .78, .75, .75, .78, .82, .85, .82, .78, .78, .80, .82),
                    Slp =     M(1002, 1004, 1008, 1012, 1014, 1014, 1014, 1014, 1012, 1008, 1004, 1002),
                    Lows =    M(.14, .14, .13, .12, .10, .08, .07, .08, .10, .12, .14, .14),
                    Gales =   M(.045, .045, .035, .02, .01, .005, .003, .005, .012, .03, .04, .045),
                    Regimes = new[] { (11, 3, "winter gales, the Aleutian low"), (6, 8, "summer fog and calms") },
                }),
                Checked(new ClimateRegion("North Pacific high", 25, 38, 145, 225, 5, 1.5)
                {
                    From =    M(290, 290, 280, 250, 200, 160, 120, 110, 120, 200, 270, 290),
                    Kn =      M(8, 8, 6, 4, 4, 5, 6, 6, 5, 4, 6, 8),
                    Var =     M(4, 4, 4, 4, 4, 5, 5, 5, 5, 4, 4, 4),
                    Rain =    M(.20, .20, .18, .15, .12, .10, .10, .12, .12, .15, .18, .20),
                    Thunder = M(.05, .05, .05, .05, .08, .12, .15, .15, .12, .08, .05, .05),
                    Snow =    All(0),
                    Fog =     M(.02, .02, .03, .04, .05, .05, .04, .03, .02, .02, .02, .02),
                    Cloud =   M(.60, .60, .58, .55, .52, .50, .48, .50, .52, .55, .58, .60),
                    Slp =     M(1018, 1018, 1019, 1020, 1022, 1024, 1025, 1024, 1022, 1020, 1019, 1018),
                    Lows =    M(.08, .08, .07, .06, .05, .03, .03, .03, .04, .05, .07, .08),
                    Gales =   M(.015, .015, .01, .006, .003, .001, 0, 0, .002, .006, .01, .015),
                    Regimes = new[] { (5, 9, "the Pacific high"), (11, 3, "winter westerlies") },
                }),
                Checked(new ClimateRegion("Sea of Japan", 38, 46.5, 127, 142, 4, 2)
                {
                    From =    M(315, 315, 320, 340, 180, 170, 170, 160, 45, 330, 320, 315),
                    Kn =      M(18, 16, 12, 8, 6, 6, 5, 5, 7, 10, 14, 17),
                    Var =     M(4, 4, 4, 4, 5, 6, 6, 6, 6, 5, 4, 4),
                    Rain =    M(.45, .40, .30, .22, .20, .25, .28, .25, .25, .28, .38, .45),
                    Thunder = M(.05, .03, .03, .03, .05, .08, .10, .12, .08, .05, .08, .08),
                    Snow =    M(.85, .85, .55, .10, 0, 0, 0, 0, 0, 0, .25, .70),
                    Fog =     M(.02, .02, .04, .08, .12, .15, .18, .10, .04, .02, .02, .02),
                    Cloud =   M(.75, .72, .65, .60, .60, .72, .75, .65, .60, .60, .70, .75),
                    Slp =     M(1024, 1022, 1018, 1014, 1012, 1008, 1006, 1008, 1014, 1018, 1022, 1024),
                    Lows =    M(.10, .10, .11, .11, .10, .08, .06, .06, .08, .10, .10, .10),
                    Gales =   M(.04, .035, .03, .015, .005, .003, .002, .003, .01, .02, .035, .04),
                    Regimes = new[] { (11, 3, "NW winter monsoon, snow"), (6, 7, "the Baiu rains"), (8, 10, "typhoon season") },
                }),
                Checked(new ClimateRegion("Sea of Okhotsk and the Kurils", 43, 62, 135, 165, 5, 2.5)
                {
                    From =    M(330, 330, 330, 10, 140, 150, 160, 170, 200, 300, 320, 330),
                    Kn =      M(15, 14, 11, 7, 5, 5, 5, 5, 6, 9, 13, 15),
                    Var =     M(5, 5, 5, 4, 4, 4, 4, 4, 4, 4, 5, 5),
                    Rain =    M(.30, .28, .25, .22, .20, .18, .18, .22, .25, .30, .32, .30),
                    Thunder = M(.01, .01, .01, .02, .03, .04, .05, .05, .03, .02, .01, .01),
                    Snow =    M(.95, .95, .85, .50, .10, 0, 0, 0, 0, .10, .60, .90),
                    Fog =     M(.02, .02, .03, .08, .25, .40, .50, .40, .20, .05, .02, .02),
                    Cloud =   M(.65, .65, .65, .70, .80, .85, .88, .85, .75, .70, .70, .68),
                    Slp =     M(1012, 1012, 1012, 1012, 1012, 1010, 1008, 1010, 1012, 1012, 1010, 1010),
                    Lows =    M(.10, .10, .10, .10, .08, .06, .05, .06, .08, .10, .10, .10),
                    Gales =   M(.04, .035, .03, .015, .005, .003, .002, .003, .01, .025, .035, .04),
                    Regimes = new[] { (5, 8, "summer fog"), (11, 3, "winter monsoon, snow and ice") },
                }),
                Checked(new ClimateRegion("East China Sea and southern Japan", 24, 38, 115, 145, 4, 2)
                {
                    From =    M(20, 20, 30, 90, 150, 200, 190, 150, 60, 30, 20, 20),
                    Kn =      M(14, 13, 10, 7, 6, 7, 6, 6, 8, 11, 13, 14),
                    Var =     M(4, 4, 4, 5, 5, 6, 6, 6, 6, 5, 4, 4),
                    Rain =    M(.20, .22, .25, .25, .30, .50, .40, .28, .28, .20, .18, .18),
                    Thunder = M(.03, .05, .08, .10, .15, .20, .25, .30, .20, .08, .05, .03),
                    Snow =    M(.10, .08, .02, 0, 0, 0, 0, 0, 0, 0, 0, .05),
                    Fog =     M(.03, .04, .07, .10, .10, .07, .04, .02, .02, .02, .02, .03),
                    Cloud =   M(.60, .65, .65, .65, .70, .85, .75, .60, .60, .55, .55, .55),
                    Slp =     M(1022, 1020, 1017, 1014, 1010, 1007, 1006, 1008, 1012, 1017, 1020, 1022),
                    Lows =    M(.08, .09, .10, .10, .09, .08, .04, .03, .04, .06, .07, .08),
                    Gales =   M(.02, .02, .02, .01, .005, .002, 0, 0, .002, .01, .015, .02),
                    Regimes = new[] { (11, 3, "NE winter monsoon"), (6, 7, "the Meiyu/Baiu rains"), (8, 10, "typhoon season") },
                }),
                Checked(new ClimateRegion("Yellow Sea", 33, 41, 118, 127, 2.5, 3)
                {
                    From =    M(340, 340, 350, 140, 170, 180, 180, 160, 30, 350, 340, 340),
                    Kn =      M(14, 12, 10, 7, 6, 6, 6, 5, 7, 10, 12, 14),
                    Var =     M(4, 4, 4, 4, 5, 5, 5, 5, 5, 4, 4, 4),
                    Rain =    M(.12, .12, .15, .18, .20, .35, .45, .35, .18, .12, .12, .12),
                    Thunder = M(.01, .02, .03, .06, .10, .15, .20, .20, .10, .04, .02, .01),
                    Snow =    M(.70, .55, .25, .02, 0, 0, 0, 0, 0, 0, .15, .55),
                    Fog =     M(.05, .08, .18, .30, .30, .25, .20, .05, .03, .03, .04, .05),
                    Cloud =   M(.45, .50, .55, .55, .55, .65, .75, .65, .50, .45, .45, .45),
                    Slp =     M(1028, 1026, 1020, 1015, 1010, 1006, 1004, 1007, 1013, 1019, 1024, 1028),
                    Lows =    M(.07, .08, .09, .09, .08, .06, .04, .03, .04, .06, .07, .07),
                    Gales =   M(.015, .015, .012, .006, .002, 0, 0, 0, 0, .004, .01, .015),
                    Regimes = new[] { (11, 2, "N winter monsoon"), (3, 6, "spring sea fog"), (7, 8, "summer monsoon rains") },
                }),
                Checked(new ClimateRegion("South China Sea", 3, 23, 88, 121, 3, 2)
                {
                    From =    M(40, 50, 70, 110, 200, 220, 225, 225, 210, 40, 40, 40),
                    Kn =      M(16, 14, 10, 7, 7, 11, 12, 11, 8, 12, 15, 16),
                    Var =     M(4, 4, 4, 5, 5, 6, 6, 6, 6, 5, 4, 4),
                    Rain =    M(.15, .10, .10, .12, .25, .35, .38, .40, .38, .28, .22, .18),
                    Thunder = M(.05, .05, .075, .125, .2, .2, .2, .2, .2, .15, .1, .06),
                    Snow =    All(0),
                    Fog =     M(.02, .04, .04, .03, .01, .01, .01, .01, .01, .01, .01, .02),
                    Cloud =   M(.55, .50, .45, .45, .60, .70, .72, .72, .70, .60, .60, .58),
                    Slp =     M(1016, 1015, 1013, 1011, 1009, 1007, 1006, 1006, 1008, 1011, 1013, 1015),
                    Lows =    All(.04),
                    Gales =   All(0),
                    Regimes = new[] { (10, 4, "NE monsoon"), (5, 5, "the monsoon's turn"), (6, 9, "SW monsoon, typhoon season") },
                }),
                Checked(new ClimateRegion("Philippine Sea", 5, 25, 121, 175, 5, 1.5)
                {
                    From =    M(60, 60, 75, 80, 90, 120, 180, 170, 120, 80, 65, 60),
                    Kn =      M(14, 14, 13, 12, 10, 7, 7, 7, 7, 10, 13, 14),
                    Var =     M(4, 4, 4, 4, 5, 6, 6, 6, 6, 5, 4, 4),
                    Rain =    M(.18, .15, .14, .15, .20, .28, .32, .34, .33, .28, .24, .20),
                    Thunder = M(.075, .075, .075, .1, .15, .175, .2, .2, .2, .15, .125, .1),
                    Snow =    All(0),
                    Fog =     All(.005),
                    Cloud =   M(.50, .48, .45, .45, .50, .60, .65, .68, .66, .60, .55, .52),
                    Slp =     M(1014, 1014, 1013, 1012, 1011, 1010, 1009, 1009, 1009, 1010, 1012, 1013),
                    Lows =    All(.04),
                    Gales =   All(0),
                    Regimes = new[] { (11, 4, "NE trades"), (7, 10, "typhoon alley, the monsoon trough") },
                }),
                Checked(new ClimateRegion("Central Pacific", 8, 32, 175, 225, 5, 2)
                {
                    From =    M(60, 60, 60, 65, 70, 75, 75, 75, 75, 70, 65, 60),
                    Kn =      M(13, 13, 14, 14, 14, 14, 15, 14, 13, 13, 13, 13),
                    Var =     All(3),
                    Rain =    M(.15, .14, .13, .12, .10, .08, .09, .10, .10, .12, .14, .15),
                    Thunder = All(.05),
                    Snow =    All(0),
                    Fog =     All(.005),
                    Cloud =   M(.50, .50, .48, .46, .44, .42, .42, .42, .44, .46, .48, .50),
                    Slp =     M(1018, 1018, 1018, 1018, 1019, 1020, 1021, 1020, 1018, 1017, 1017, 1018),
                    Lows =    M(.05, .05, .04, .03, .02, .02, .02, .02, .02, .03, .04, .05),
                    Gales =   M(.005, .005, .003, 0, 0, 0, 0, 0, 0, 0, .003, .005),
                    Regimes = new[] { (1, 12, "NE trades") },
                }),
                Checked(new ClimateRegion("Equatorial Pacific", -10, 5, 88, 225, 4, 1.5)
                {
                    From =    M(320, 320, 330, 90, 120, 130, 130, 130, 130, 120, 330, 320),
                    Kn =      M(4, 4, 3, 2, 4, 5, 5, 5, 4, 3, 3, 4),
                    Var =     All(4),
                    Rain =    M(.40, .40, .38, .35, .33, .32, .32, .32, .33, .35, .37, .40),
                    Thunder = All(.25),
                    Snow =    All(0),
                    Fog =     All(.005),
                    Cloud =   All(.65),
                    Slp =     All(1010),
                    Lows =    All(.04),
                    Gales =   All(0),
                    Regimes = new[] { (1, 12, "doldrums, tropical showers") },
                }),
                Checked(new ClimateRegion("South-east trades", -32, -10, 88, 225, 4, 1.5)
                {
                    From =    M(100, 100, 110, 120, 125, 130, 130, 130, 125, 120, 110, 100),
                    Kn =      M(10, 10, 11, 12, 13, 14, 14, 14, 13, 12, 11, 10),
                    Var =     All(4),
                    Rain =    M(.25, .27, .25, .18, .15, .13, .12, .12, .12, .14, .18, .22),
                    Thunder = M(.15, .15, .15, .1, .05, .04, .03, .03, .04, .06, .1, .125),
                    Snow =    All(0),
                    Fog =     All(.01),
                    Cloud =   M(.55, .58, .55, .50, .48, .45, .42, .42, .43, .46, .50, .53),
                    Slp =     M(1010, 1010, 1012, 1014, 1016, 1018, 1019, 1018, 1017, 1015, 1013, 1011),
                    Lows =    All(.04),
                    Gales =   M(.005, .005, .005, .008, .01, .01, .01, .01, .01, .008, .005, .005),
                    Regimes = new[] { (5, 10, "SE trades"), (11, 4, "SE trades, cyclone season") },
                }),
                Checked(new ClimateRegion("North Australian monsoon", -18, -6, 105, 145, 4, 2)
                {
                    From =    M(300, 300, 290, 110, 120, 120, 120, 120, 120, 110, 100, 300),
                    Kn =      M(7, 7, 5, 8, 11, 12, 12, 12, 10, 8, 4, 6),
                    Var =     All(4),
                    Rain =    M(.40, .42, .35, .18, .08, .05, .04, .04, .05, .10, .20, .33),
                    Thunder = M(.25, .25, .25, .175, .1, .05, .025, .025, .05, .15, .225, .25),
                    Snow =    All(0),
                    Fog =     All(.005),
                    Cloud =   M(.70, .72, .65, .45, .35, .30, .28, .28, .30, .38, .50, .62),
                    Slp =     M(1006, 1006, 1008, 1011, 1013, 1014, 1014, 1014, 1013, 1011, 1009, 1007),
                    Lows =    All(.04),
                    Gales =   All(0),
                    Regimes = new[] { (12, 3, "NW monsoon, cyclone season"), (5, 10, "SE trades, the dry season") },
                }),
                Checked(new ClimateRegion("Roaring Forties", -62, -36, 75, 225, 5, 1.5)
                {
                    From =    M(270, 270, 270, 275, 280, 285, 285, 280, 275, 270, 270, 270),
                    Kn =      M(13, 13, 14, 15, 16, 16, 16, 16, 15, 14, 13, 13),
                    Var =     All(5),
                    Rain =    M(.35, .35, .36, .38, .40, .40, .40, .40, .38, .37, .36, .35),
                    Thunder = All(.03),
                    Snow =    M(.02, .02, .02, .04, .06, .08, .08, .08, .06, .04, .02, .02),
                    Fog =     All(.03),
                    Cloud =   All(.78),
                    Slp =     M(1012, 1012, 1012, 1010, 1010, 1010, 1010, 1010, 1010, 1010, 1011, 1012),
                    Lows =    All(.14),
                    Gales =   M(.02, .02, .022, .025, .03, .03, .03, .03, .028, .025, .022, .02),
                    Regimes = new[] { (1, 12, "westerlies, the Roaring Forties") },
                }),
                Checked(new ClimateRegion("Siberia and Manchuria", 42, 77, 75, 135, 5, 1)
                {
                    From =    M(315, 315, 315, 300, 270, 200, 180, 200, 270, 300, 315, 315),
                    Kn =      M(6, 6, 5, 4, 3, 3, 3, 3, 4, 5, 6, 6),
                    Var =     M(4, 4, 4, 4, 4, 3, 3, 3, 4, 4, 4, 4),
                    Rain =    M(.10, .10, .12, .15, .22, .30, .35, .32, .22, .15, .12, .10),
                    Thunder = M(0, 0, 0, .02, .08, .15, .20, .15, .05, 0, 0, 0),
                    Snow =    M(.98, .98, .90, .50, .10, 0, 0, 0, .05, .40, .90, .98),
                    Fog =     All(.03),
                    Cloud =   M(.40, .40, .45, .50, .55, .62, .68, .65, .55, .50, .45, .40),
                    Slp =     M(1036, 1034, 1026, 1018, 1012, 1006, 1004, 1007, 1014, 1022, 1030, 1035),
                    Lows =    All(.05),
                    Gales =   All(.005),
                    Regimes = new[] { (11, 3, "the Siberian high"), (6, 8, "summer rains") },
                }),
                Checked(new ClimateRegion("China mainland", 20, 42, 98, 121, 4, 1)
                {
                    From =    M(0, 0, 10, 120, 160, 180, 180, 170, 40, 10, 0, 0),
                    Kn =      M(8, 7, 6, 4, 4, 5, 5, 4, 5, 6, 7, 8),
                    Var =     All(3),
                    Rain =    M(.10, .12, .18, .25, .32, .40, .40, .35, .25, .15, .10, .08),
                    Thunder = M(.02, .03, .08, .15, .25, .30, .35, .35, .20, .08, .03, .02),
                    Snow =    M(.40, .30, .10, 0, 0, 0, 0, 0, 0, 0, .05, .30),
                    Fog =     M(.05, .06, .06, .05, .03, .02, .02, .02, .03, .05, .06, .06),
                    Cloud =   M(.50, .58, .62, .65, .65, .70, .68, .62, .55, .45, .45, .45),
                    Slp =     M(1030, 1028, 1022, 1015, 1009, 1004, 1002, 1004, 1011, 1019, 1025, 1029),
                    Lows =    All(.05),
                    Gales =   All(0),
                    Regimes = new[] { (11, 3, "N winter monsoon"), (5, 8, "summer monsoon rains") },
                }),
            },
            Basins = new[]
            {
                // (WPAC: ~26 a year, 60 % typhoons, peak Aug-Sep; the South China Sea's own in the summer monsoon.)
                new TropicalBasin
                {
                    Id = "wpac", Word = "Typhoon",
                    Count =   M(0.3, 0.2, 0.4, 0.7, 1.1, 1.7, 3.7, 5.6, 4.9, 3.8, 2.4, 1.1),
                    Boxes = new[]
                    {
                        (5.0, 14.0, 128.0, 160.0, M(1, 1, 1, 1, .6, .3, .1, .05, .1, .4, .8, 1)),
                        (10.0, 22.0, 125.0, 165.0, M(0, 0, 0, .2, .4, .6, 1, 1, 1, .7, .3, .05)),
                        (10.0, 20.0, 110.0, 120.0, M(0, 0, 0, .05, .3, .45, .35, .3, .3, .2, .05, 0)),
                    },
                    CoolLat = M(25, 25, 26, 28, 30, 32, 35, 36, 34, 31, 28, 26),
                    Recurve = M(15, 15, 16, 18, 20, 23, 26, 27, 25, 22, 18, 16),
                    TyphoonShare = 0.65,
                    Names = new[]
                    {
                        "Elsie", "Fabian", "Gay", "Hal", "Irma", "Jeff", "Kit", "Lee", "Mamie", "Nelson", "Odessa", "Pat", "Ruby", "Skip",
                        "Tess", "Val", "Winona", "Andy", "Brenda", "Cecil", "Dot", "Ellis", "Faye", "Gordon", "Hope", "Irving", "Judy",
                        "Ken", "Lola", "Mac", "Nancy", "Owen", "Peggy", "Roger", "Sarah", "Tip", "Vera", "Wayne",
                    },
                },
                // (The Australian region and the south-west Pacific: ~14 a season inside the theatre, Nov-Apr.)
                new TropicalBasin
                {
                    Id = "south", Word = "Cyclone", South = true, SeasonStart = 7,
                    Count =   M(3.3, 3.5, 3.0, 1.4, 0.3, 0.05, 0.03, 0.03, 0.05, 0.15, 0.6, 2.0),
                    Boxes = new[]
                    {
                        (-18.0, -8.0, 105.0, 140.0, All(1)),
                        (-20.0, -9.0, 145.0, 190.0, All(1.2)),
                    },
                    CoolLat = M(-30, -30, -29, -27, -25, -24, -24, -24, -25, -26, -28, -29),
                    Recurve = M(-20, -20, -19, -18, -17, -16, -16, -16, -17, -18, -19, -20),
                    TyphoonShare = 0.5,
                    Names = new[]
                    {
                        "Alby", "Bobby", "Clare", "Dominic", "Elinor", "Frank", "Gwenda", "Harold", "Ivy", "Jason", "Kathy", "Lindsay",
                        "Mavis", "Neville", "Orla", "Pierre", "Rosa", "Sid", "Tanya", "Victor", "Winsome",
                    },
                },
            },
            Land = new[]
            {
                (8.0, 22.0, 98.0, 109.5), (22.0, 42.0, 98.0, 120.5), (34.5, 42.5, 126.0, 129.5), (42.0, 77.0, 75.0, 135.0),
                (12.5, 18.6, 120.0, 122.5), (22.0, 25.3, 120.1, 121.9), (-38.0, -12.0, 114.0, 153.0), (-4.0, 7.0, 109.0, 119.0),
            },
        };

        // ---------------------------------------------------------------------------------------------------------------------------
        // The North Atlantic and the European seas (Hold the Gap: bounds 29.5..78 N, 80 W..45 E).
        public static readonly WeatherTheatre Atlantic = new WeatherTheatre
        {
            Id = AtlanticId,
            Name = "North Atlantic",
            DefaultBounds = new GeoBounds { latMin = 29.5, latMax = 78, lonMin = -80, lonMax = 45 },
            //                Jan  Feb  Mar  Apr  May  Jun  Jul  Aug  Sep  Oct  Nov  Dec
            RidgeN = M(28, 28, 29, 30, 32, 34, 36, 36, 33, 30, 29, 28),
            WesterlyN = M(26, 26, 24, 21, 18, 15, 13, 13, 16, 20, 23, 26),
            RidgeS = M(-30, -30, -30, -28, -27, -26, -25, -26, -27, -28, -29, -30),
            WesterlyS = All(22),
            Fallback = Checked(new ClimateRegion("North Atlantic", -90, 90, -180, 180, 0, 1)
            {
                From = All(260), Kn = All(5), Var = All(8), Rain = All(0.28), Thunder = All(0.05), Snow = All(0.15), Fog = All(0.04), Cloud = All(0.7),
                Slp = All(1014), Lows = All(0.1), Gales = All(0.01),
            }),
            Regions = new[]
            {
                Checked(new ClimateRegion("North Atlantic", 40, 62, -70, -10, 6, 1)
                {
                    From =    M(260, 260, 265, 270, 270, 260, 250, 250, 255, 260, 260, 260),
                    Kn =      M(15, 14, 12, 9, 7, 6, 6, 6, 8, 11, 13, 15),
                    Var =     M(6, 6, 5, 5, 4, 4, 4, 4, 4, 5, 5, 6),
                    Rain =    M(.40, .37, .34, .30, .26, .24, .24, .26, .30, .36, .40, .42),
                    Thunder = M(.03, .03, .03, .03, .04, .05, .05, .05, .04, .03, .03, .03),
                    Snow =    M(.25, .25, .15, .05, 0, 0, 0, 0, 0, 0, .05, .18),
                    Fog =     M(.03, .03, .05, .08, .12, .15, .15, .10, .06, .04, .03, .03),
                    Cloud =   M(.82, .80, .78, .75, .75, .75, .76, .76, .78, .80, .82, .83),
                    Slp =     M(1006, 1007, 1009, 1012, 1014, 1016, 1017, 1016, 1013, 1010, 1007, 1006),
                    Lows =    M(.14, .14, .13, .12, .10, .09, .08, .09, .11, .13, .14, .14),
                    Gales =   M(.055, .05, .04, .025, .012, .006, .004, .008, .006, .035, .05, .055),
                    Regimes = new[] { (9, 3, "westerlies, autumn and winter gales"), (5, 8, "summer westerlies") },
                }),
                Checked(new ClimateRegion("Iceland and the GIUK gap", 58, 68, -45, 0, 5, 2)
                {
                    From =    M(230, 230, 240, 250, 250, 240, 230, 230, 230, 230, 230, 230),
                    Kn =      M(12, 12, 10, 7, 5, 4, 4, 5, 6, 10, 12, 12),
                    Var =     M(7, 7, 6, 5, 4, 4, 4, 4, 4, 6, 7, 7),
                    Rain =    M(.45, .43, .40, .33, .28, .26, .27, .30, .36, .42, .45, .46),
                    Thunder = All(.02),
                    Snow =    M(.45, .45, .40, .25, .08, 0, 0, 0, .02, .12, .30, .42),
                    Fog =     M(.03, .03, .04, .06, .10, .14, .16, .12, .06, .04, .03, .03),
                    Cloud =   M(.85, .84, .82, .80, .80, .82, .84, .84, .84, .85, .85, .86),
                    Slp =     M(998, 1000, 1004, 1010, 1013, 1012, 1011, 1010, 1006, 1002, 999, 997),
                    Lows =    All(.15),
                    Gales =   M(.07, .065, .05, .03, .012, .005, .004, .008, .006, .045, .06, .07),
                    Regimes = new[] { (9, 3, "the Iceland low, gales"), (5, 8, "calmer summer seas") },
                }),
                Checked(new ClimateRegion("Grand Banks and Newfoundland", 40, 52, -70, -44, 3, 3)
                {
                    From =    M(290, 290, 290, 250, 220, 215, 215, 220, 250, 270, 280, 290),
                    Kn =      M(14, 13, 11, 8, 7, 8, 8, 7, 8, 10, 12, 14),
                    Var =     M(5, 5, 5, 5, 4, 4, 4, 4, 4, 5, 5, 5),
                    Rain =    M(.38, .36, .34, .30, .26, .24, .22, .24, .28, .32, .36, .38),
                    Thunder = M(.02, .02, .02, .03, .04, .05, .06, .06, .05, .04, .03, .02),
                    Snow =    M(.45, .45, .35, .10, 0, 0, 0, 0, 0, .02, .15, .35),
                    Fog =     M(.06, .08, .12, .22, .35, .45, .50, .40, .22, .10, .06, .05),
                    Cloud =   M(.78, .76, .74, .75, .80, .82, .82, .78, .74, .74, .76, .78),
                    Slp =     M(1008, 1009, 1011, 1014, 1015, 1016, 1016, 1016, 1015, 1013, 1011, 1009),
                    Lows =    All(.13),
                    Gales =   M(.05, .05, .04, .02, .008, .004, .003, .006, .008, .035, .045, .05),
                    Regimes = new[] { (4, 8, "summer fog off Newfoundland"), (10, 3, "winter gales, the Labrador cold") },
                }),
                Checked(new ClimateRegion("North American east coast", 30, 60, -95, -66, 4, 1)
                {
                    From =    M(300, 300, 300, 270, 230, 220, 220, 220, 240, 280, 300, 300),
                    Kn =      M(9, 9, 8, 6, 5, 5, 5, 5, 5, 7, 8, 9),
                    Var =     M(5, 5, 5, 4, 4, 4, 4, 4, 4, 5, 5, 5),
                    Rain =    All(.25),
                    Thunder = M(.03, .03, .05, .10, .18, .25, .25, .25, .15, .08, .04, .03),
                    Snow =    M(.50, .50, .35, .08, 0, 0, 0, 0, 0, .02, .15, .40),
                    Fog =     M(.03, .03, .04, .05, .07, .08, .08, .06, .05, .04, .03, .03),
                    Cloud =   All(.6),
                    Slp =     M(1018, 1018, 1016, 1014, 1014, 1014, 1014, 1015, 1016, 1017, 1017, 1018),
                    Lows =    All(.12),
                    Gales =   M(.04, .04, .03, .015, .006, .003, .003, .005, .005, .025, .035, .04),
                    Regimes = new[] { (11, 3, "NW winter winds off the continent"), (6, 9, "summer south-westerlies") },
                }),
                Checked(new ClimateRegion("Subtropical Atlantic", 20, 40, -80, -10, 5, 1.5)
                {
                    From =    M(260, 260, 270, 290, 330, 10, 20, 10, 0, 300, 270, 260),
                    Kn =      M(8, 8, 7, 6, 6, 8, 9, 8, 6, 6, 7, 8),
                    Var =     M(5, 5, 4, 4, 4, 3, 3, 3, 4, 4, 5, 5),
                    Rain =    M(.22, .20, .18, .14, .10, .08, .08, .10, .12, .16, .20, .22),
                    Thunder = M(.10, .10, .10, .10, .12, .15, .18, .20, .20, .15, .10, .10),
                    Snow =    All(0),
                    Fog =     All(.02),
                    Cloud =   M(.58, .56, .52, .48, .42, .38, .35, .38, .45, .50, .55, .58),
                    Slp =     M(1020, 1020, 1020, 1021, 1022, 1024, 1025, 1023, 1021, 1020, 1019, 1020),
                    Lows =    M(.09, .09, .08, .07, .05, .03, .02, .03, .04, .06, .08, .09),
                    Gales =   M(.015, .015, .012, .006, .003, .001, .001, .001, .003, .008, .012, .015),
                    Regimes = new[] { (5, 9, "the Azores high, hurricane season"), (11, 3, "winter westerlies") },
                }),
                Checked(new ClimateRegion("Norwegian Sea", 62, 72, -10, 20, 4, 2)
                {
                    From =    M(210, 210, 220, 230, 250, 280, 300, 280, 240, 220, 210, 210),
                    Kn =      M(13, 12, 10, 6, 4, 4, 4, 4, 6, 9, 12, 13),
                    Var =     M(7, 7, 6, 5, 4, 3, 3, 4, 5, 6, 7, 7),
                    Rain =    M(.45, .42, .38, .30, .25, .25, .27, .30, .38, .42, .45, .46),
                    Thunder = All(.02),
                    Snow =    M(.70, .70, .60, .35, .12, 0, 0, 0, .05, .25, .55, .70),
                    Fog =     M(.02, .02, .03, .05, .08, .12, .14, .10, .05, .03, .02, .02),
                    Cloud =   M(.82, .80, .78, .75, .72, .72, .74, .78, .82, .84, .84, .84),
                    Slp =     M(1002, 1003, 1006, 1011, 1013, 1012, 1011, 1010, 1007, 1004, 1003, 1002),
                    Lows =    All(.14),
                    Gales =   M(.05, .045, .035, .02, .008, .003, .002, .005, .006, .032, .044, .05),
                    Regimes = new[] { (9, 3, "winter gales, polar lows"), (5, 8, "light summer winds") },
                }),
                Checked(new ClimateRegion("Greenland Sea and the Denmark Strait", 66, 82, -35, 15, 4, 1.5)
                {
                    From =    M(20, 20, 20, 20, 30, 40, 40, 30, 20, 20, 20, 20),
                    Kn =      M(8, 8, 7, 5, 4, 3, 3, 3, 5, 7, 8, 8),
                    Var =     M(6, 6, 5, 4, 4, 3, 3, 3, 4, 5, 6, 6),
                    Rain =    M(.35, .35, .33, .30, .28, .28, .30, .32, .36, .38, .36, .35),
                    Thunder = All(0),
                    Snow =    M(.95, .95, .90, .80, .50, .15, .05, .10, .35, .70, .90, .95),
                    Fog =     M(.02, .02, .03, .06, .12, .22, .28, .22, .10, .04, .02, .02),
                    Cloud =   All(.78),
                    Slp =     M(1008, 1008, 1010, 1013, 1014, 1012, 1011, 1010, 1009, 1008, 1008, 1008),
                    Lows =    All(.10),
                    Gales =   M(.04, .04, .03, .015, .006, .003, .003, .005, .005, .03, .035, .04),
                    Regimes = new[] { (10, 4, "Arctic north-easterlies, snow"), (6, 8, "summer fog at the ice edge") },
                }),
                Checked(new ClimateRegion("Barents Sea", 68, 82, 15, 60, 4, 2)
                {
                    From =    M(230, 230, 220, 180, 90, 30, 30, 30, 90, 200, 230, 230),
                    Kn =      M(9, 9, 8, 6, 5, 5, 5, 5, 6, 8, 9, 9),
                    Var =     M(6, 6, 5, 5, 4, 3, 3, 4, 5, 5, 6, 6),
                    Rain =    M(.35, .33, .30, .28, .25, .25, .28, .32, .38, .40, .38, .36),
                    Thunder = All(0),
                    Snow =    M(.95, .95, .95, .85, .55, .10, 0, .05, .30, .75, .90, .95),
                    Fog =     M(.03, .03, .04, .08, .18, .30, .40, .30, .12, .05, .03, .03),
                    Cloud =   M(.80, .80, .78, .78, .82, .85, .88, .88, .86, .84, .82, .80),
                    Slp =     M(1006, 1007, 1010, 1014, 1015, 1012, 1011, 1010, 1009, 1007, 1006, 1006),
                    Lows =    All(.12),
                    Gales =   M(.045, .04, .035, .02, .008, .003, .002, .005, .006, .03, .04, .045),
                    Regimes = new[] { (6, 8, "summer fog"), (10, 4, "polar night, gales and snow") },
                }),
                Checked(new ClimateRegion("North Sea", 51, 61, -4, 10, 3, 2.5)
                {
                    From =    M(240, 240, 250, 270, 300, 290, 260, 250, 240, 230, 230, 235),
                    Kn =      M(10, 9, 7, 4, 3, 3, 4, 4, 5, 7, 9, 10),
                    Var =     M(6, 6, 5, 5, 4, 4, 4, 4, 5, 5, 6, 6),
                    Rain =    M(.40, .35, .33, .28, .25, .25, .27, .30, .33, .38, .40, .42),
                    Thunder = M(.02, .02, .02, .03, .05, .06, .06, .06, .04, .03, .02, .02),
                    Snow =    M(.20, .20, .12, .03, 0, 0, 0, 0, 0, 0, .05, .15),
                    Fog =     M(.05, .05, .07, .08, .08, .06, .05, .05, .06, .07, .06, .06),
                    Cloud =   M(.78, .75, .70, .65, .62, .62, .64, .65, .68, .74, .78, .80),
                    Slp =     M(1010, 1011, 1012, 1014, 1015, 1015, 1015, 1014, 1013, 1011, 1010, 1010),
                    Lows =    All(.13),
                    Gales =   M(.04, .035, .028, .016, .006, .003, .002, .005, .006, .028, .036, .04),
                    Regimes = new[] { (10, 3, "winter gales"), (4, 9, "westerlies") },
                }),
                Checked(new ClimateRegion("Baltic Sea", 53.5, 66, 9, 30, 3, 2.5)
                {
                    From =    M(230, 230, 240, 250, 270, 280, 270, 250, 230, 220, 220, 225),
                    Kn =      M(8, 7, 5, 3, 2, 2, 3, 3, 4, 6, 7, 8),
                    Var =     M(5, 5, 5, 4, 4, 4, 4, 4, 4, 5, 5, 5),
                    Rain =    M(.35, .30, .25, .22, .22, .25, .30, .32, .30, .35, .38, .38),
                    Thunder = M(.01, .01, .02, .04, .08, .12, .15, .12, .06, .03, .01, .01),
                    Snow =    M(.70, .70, .50, .15, 0, 0, 0, 0, 0, .05, .35, .60),
                    Fog =     M(.06, .07, .08, .10, .08, .05, .04, .05, .07, .08, .07, .06),
                    Cloud =   M(.82, .78, .70, .62, .58, .58, .60, .62, .68, .76, .84, .86),
                    Slp =     M(1012, 1013, 1014, 1015, 1015, 1013, 1012, 1012, 1013, 1013, 1012, 1012),
                    Lows =    All(.11),
                    Gales =   M(.02, .018, .012, .006, .003, .001, .001, .002, .007, .015, .02, .022),
                    Regimes = new[] { (11, 3, "winter, snow and ice"), (10, 10, "autumn gales"), (5, 8, "light summer winds") },
                }),
                Checked(new ClimateRegion("Bay of Biscay and Iberia", 36, 48, -18, -1, 3, 2)
                {
                    From =    M(250, 250, 260, 290, 320, 340, 350, 350, 330, 270, 250, 250),
                    Kn =      M(8, 8, 6, 5, 6, 8, 10, 9, 6, 5, 7, 8),
                    Var =     M(5, 5, 5, 4, 4, 3, 3, 3, 4, 5, 5, 5),
                    Rain =    M(.30, .28, .25, .24, .20, .14, .08, .10, .16, .26, .30, .32),
                    Thunder = M(.04, .04, .05, .06, .08, .10, .10, .10, .08, .06, .04, .04),
                    Snow =    All(0),
                    Fog =     M(.03, .03, .04, .05, .06, .07, .07, .06, .05, .04, .03, .03),
                    Cloud =   M(.66, .64, .60, .58, .52, .45, .38, .40, .48, .58, .64, .68),
                    Slp =     M(1018, 1017, 1016, 1016, 1017, 1019, 1020, 1019, 1018, 1017, 1017, 1018),
                    Lows =    All(.11),
                    Gales =   M(.028, .024, .02, .01, .004, .002, .001, .002, .006, .016, .024, .028),
                    Regimes = new[] { (10, 3, "winter westerly gales"), (6, 9, "the Portuguese northerlies") },
                }),
                Checked(new ClimateRegion("Western Mediterranean", 36, 44.5, -5, 10, 2.5, 2.5)
                {
                    From =    M(320, 320, 320, 300, 290, 290, 320, 320, 320, 320, 320, 320),
                    Kn =      M(9, 9, 8, 6, 5, 4, 4, 4, 5, 7, 8, 9),
                    Var =     M(5, 5, 4, 4, 4, 3, 3, 3, 4, 4, 5, 5),
                    Rain =    M(.22, .20, .20, .20, .15, .08, .04, .06, .12, .20, .24, .24),
                    Thunder = M(.10, .10, .10, .15, .20, .25, .30, .30, .30, .25, .15, .10),
                    Snow =    M(.02, .02, .01, 0, 0, 0, 0, 0, 0, 0, .01, .02),
                    Fog =     All(.02),
                    Cloud =   M(.52, .50, .50, .48, .40, .28, .18, .22, .35, .48, .52, .54),
                    Slp =     M(1018, 1017, 1015, 1014, 1015, 1016, 1016, 1015, 1016, 1016, 1017, 1018),
                    Lows =    All(.10),
                    Gales =   M(.015, .015, .012, .008, .003, .001, .001, .001, .004, .01, .015, .015),
                    Regimes = new[] { (10, 4, "the mistral and Genoa lows"), (6, 8, "summer calms, the mistral now and then") },
                }),
                Checked(new ClimateRegion("Central and eastern Mediterranean", 30, 40, 10, 36, 3, 2)
                {
                    From =    M(290, 290, 290, 290, 300, 320, 330, 330, 320, 300, 290, 290),
                    Kn =      M(6, 6, 5, 4, 4, 5, 6, 6, 5, 4, 5, 6),
                    Var =     M(5, 5, 4, 4, 3, 3, 3, 3, 4, 4, 5, 5),
                    Rain =    M(.25, .22, .18, .12, .07, .03, .01, .01, .05, .12, .20, .25),
                    Thunder = M(.15, .15, .15, .15, .15, .15, .10, .10, .20, .25, .20, .15),
                    Snow =    All(0),
                    Fog =     M(.01, .01, .02, .03, .03, .02, .01, .01, .01, .01, .01, .01),
                    Cloud =   M(.50, .48, .42, .35, .25, .12, .06, .06, .15, .30, .42, .50),
                    Slp =     M(1017, 1016, 1014, 1013, 1013, 1011, 1009, 1009, 1012, 1015, 1017, 1018),
                    Lows =    All(.09),
                    Gales =   M(.01, .01, .008, .004, .002, 0, 0, 0, .002, .005, .009, .011),
                    Regimes = new[] { (10, 4, "winter lows"), (5, 9, "dry summer north-westerlies") },
                }),
                Checked(new ClimateRegion("Aegean Sea", 35, 41, 22, 28.5, 1.8, 4)
                {
                    From =    M(20, 20, 10, 350, 350, 10, 15, 15, 15, 20, 20, 20),
                    Kn =      M(6, 6, 5, 4, 6, 11, 16, 16, 11, 7, 6, 6),
                    Var =     M(4, 4, 4, 4, 3, 3, 3, 3, 3, 4, 4, 4),
                    Rain =    M(.25, .22, .18, .12, .07, .03, .01, .01, .04, .12, .20, .25),
                    Thunder = All(.12),
                    Snow =    M(.03, .03, .01, 0, 0, 0, 0, 0, 0, 0, 0, .02),
                    Fog =     All(.01),
                    Cloud =   M(.52, .48, .42, .35, .25, .12, .05, .05, .12, .30, .42, .50),
                    Slp =     M(1018, 1017, 1015, 1013, 1013, 1011, 1008, 1008, 1011, 1015, 1017, 1018),
                    Lows =    All(.09),
                    Gales =   M(.01, .01, .008, .004, .002, 0, 0, 0, .001, .005, .009, .01),
                    Regimes = new[] { (6, 9, "the meltemi"), (11, 3, "winter lows, the bora") },
                }),
                Checked(new ClimateRegion("Black Sea", 40.5, 47, 27.5, 42, 2, 3)
                {
                    From =    M(30, 30, 40, 90, 120, 270, 300, 300, 40, 40, 30, 30),
                    Kn =      M(8, 8, 6, 4, 3, 3, 4, 4, 5, 6, 7, 8),
                    Var =     M(5, 5, 4, 4, 3, 3, 3, 3, 4, 4, 5, 5),
                    Rain =    M(.30, .28, .25, .22, .20, .18, .15, .14, .18, .24, .28, .30),
                    Thunder = M(.03, .03, .05, .10, .20, .30, .30, .30, .20, .08, .04, .03),
                    Snow =    M(.35, .35, .20, .03, 0, 0, 0, 0, 0, 0, .08, .25),
                    Fog =     M(.05, .06, .07, .08, .06, .03, .02, .02, .03, .05, .06, .06),
                    Cloud =   M(.72, .70, .65, .58, .52, .42, .35, .35, .42, .55, .66, .72),
                    Slp =     M(1022, 1021, 1019, 1016, 1015, 1013, 1011, 1012, 1016, 1019, 1021, 1022),
                    Lows =    All(.10),
                    Gales =   M(.015, .015, .01, .005, .002, .001, .001, .001, .004, .01, .012, .015),
                    Regimes = new[] { (10, 3, "NE winter storms"), (5, 9, "summer, squalls") },
                }),
                Checked(new ClimateRegion("European mainland", 44, 72, -2, 60, 4, 0.5)
                {
                    From =    M(250, 250, 260, 270, 280, 280, 270, 260, 250, 250, 250, 250),
                    Kn =      All(4),
                    Var =     M(4, 4, 4, 4, 3, 3, 3, 3, 4, 4, 4, 4),
                    Rain =    M(.30, .28, .25, .25, .28, .30, .30, .28, .25, .28, .30, .30),
                    Thunder = M(0, 0, .02, .05, .12, .18, .20, .18, .08, .02, 0, 0),
                    Snow =    M(.70, .65, .45, .10, 0, 0, 0, 0, 0, .10, .40, .65),
                    Fog =     M(.06, .06, .05, .04, .03, .03, .03, .04, .06, .07, .07, .06),
                    Cloud =   M(.78, .75, .68, .62, .60, .58, .58, .58, .62, .72, .80, .82),
                    Slp =     M(1020, 1019, 1017, 1015, 1014, 1012, 1011, 1012, 1015, 1018, 1019, 1020),
                    Lows =    All(.09),
                    Gales =   M(.015, .015, .01, .005, .002, .001, .001, .001, .004, .01, .012, .015),
                    Regimes = new[] { (11, 3, "continental winter"), (6, 8, "continental summer") },
                }),
            },
            Basins = new[]
            {
                // (The North Atlantic hurricanes, ~10 a year, Aug-Oct; those that recurve off America cross the theatre's south-west.)
                new TropicalBasin
                {
                    Id = "atlantic", Word = "Hurricane",
                    Count =   M(0.02, 0.01, 0.02, 0.05, 0.1, 0.5, 0.8, 2.5, 3.5, 1.8, 0.6, 0.1),
                    Boxes = new[]
                    {
                        (12.0, 20.0, -60.0, -30.0, M(0, 0, 0, 0, 0, .1, .4, 1, 1, .3, 0, 0)),
                        (18.0, 30.0, -80.0, -55.0, M(1, 1, 1, 1, 1, 1, .8, .6, .6, 1, 1, 1)),
                    },
                    CoolLat = M(28, 28, 28, 29, 31, 34, 37, 39, 38, 35, 31, 29),
                    Recurve = M(24, 24, 24, 25, 26, 27, 29, 30, 29, 27, 25, 24),
                    TyphoonShare = 0.55,
                    Names = new[]
                    {
                        "Agnes", "Betty", "Carrie", "Dawn", "Edna", "Felice", "Gerda", "Harriet", "Ilene", "Jane", "Kara", "Lucille",
                        "Mae", "Nadine", "Odette", "Polly", "Rachel", "Sophie", "Theresa", "Vicky", "Wilna",
                    },
                },
            },
            Land = new[]
            {
                (25.0, 33.0, -100.0, -81.0), (33.0, 37.0, -100.0, -77.0), (37.0, 41.0, -100.0, -74.5), (41.0, 45.0, -100.0, -70.5),
                (45.0, 49.0, -100.0, -65.0), (49.0, 62.0, -100.0, -60.0), (36.0, 44.0, -9.5, -1.5), (43.0, 51.0, -1.0, 8.0),
                (50.0, 58.5, -5.5, 1.5), (58.0, 71.0, 6.0, 30.0), (45.0, 54.0, 8.0, 30.0), (47.0, 70.0, 30.0, 60.0),
                (36.5, 40.8, 28.0, 45.0), (25.0, 31.5, -10.0, 32.0), (31.5, 35.5, -10.0, 10.0),
            },
        };
    }
}
