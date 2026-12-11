using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// (The statistics study) The runs' files (StatisticsRunTests.Batch) turned into the data the statistics page reads: a record a run, the daily
// series a run, and per setting the battles, the game master's arrivals, the map's layers and one war to replay. No Python or Node on the
// author's machine, so this is done here. DCM_STATS_AGG=1 only; DCM_STATS_OUT the runs' folder, DCM_STATS_AGG_OUT where the data goes.
internal static class StatisticsAggregateTests
{
    private const int SeriesStep = 3, MapStep = 10, DensityDays = 30, BucketDays = 10, MaxDays = 300, ReplayStep = 2;
    private const double Bin = 2.0;
    private static readonly string[] Sides = { "blue", "red" };

    private sealed class Csv
    {
        public readonly Dictionary<string, int> Col = new Dictionary<string, int>(StringComparer.Ordinal);
        public readonly List<string[]> Rows = new List<string[]>();

        public static Csv Read(string path)
        {
            var csv = new Csv();
            if (!File.Exists(path))
                return csv;
            bool head = true;
            foreach (string line in File.ReadLines(path))
            {
                string[] f = Split(line);
                if (head)
                {
                    for (int i = 0; i < f.Length; i++)
                        csv.Col[f[i]] = i;
                    head = false;
                }
                else if (f.Length > 0)
                    csv.Rows.Add(f);
            }
            return csv;
        }

        private static string[] Split(string line)
        {
            var fields = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == '"')
                    quoted = !quoted;
                else if (c == ',' && !quoted)
                {
                    fields.Add(sb.ToString());
                    sb.Clear();
                }
                else
                    sb.Append(c);
            }
            fields.Add(sb.ToString());
            return fields.ToArray();
        }

        public int I(string name) => Col.TryGetValue(name, out int i) ? i : -1;
        public string S(string[] row, string name) => Col.TryGetValue(name, out int i) && i < row.Length ? row[i] : "";
        public double D(string[] row, string name) => Num(S(row, name));
    }

    private static double Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;

    private static object N(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : Math.Abs(v - Math.Round(v)) < 1e-9 ? (object)(long)Math.Round(v) : Math.Round(v, 2);

    private sealed class Run
    {
        public string Stem, Campaign, Mode, Difficulty, Force, Player, Enemy;
        public int Seed;
        public double DaysRun;
        public JObject Meta;
        public string Key => $"{Campaign}__{Mode}__{Difficulty}__{Force}";
        public string Group => $"{Campaign}__{Mode}";
        public string Cell => $"{Difficulty}|{Force}";
        public int LastDay => (int)Math.Floor(DaysRun + 1e-6);
    }

    // What a setting's runs add up to.
    private sealed class CellAgg
    {
        public readonly List<Run> Runs = new List<Run>();
        public readonly Dictionary<string, double[]> BattleByRegion = new Dictionary<string, double[]>(), BattleByKind = new Dictionary<string, double[]>();
        public readonly Dictionary<int, double[]> BattleByBucket = new Dictionary<int, double[]>();
        public readonly Dictionary<(string Region, int Period), double[]> BattleByRegionPeriod = new Dictionary<(string, int), double[]>();
        public readonly Dictionary<(int Period, int La, int Lo), double[]> BattleGrid = new Dictionary<(int, int, int), double[]>();
        public readonly Dictionary<(string Region, string Side, string Navy), double[]> NavyMet = new Dictionary<(string, string, string), double[]>();
        public readonly Dictionary<(string Region, string Nation, string Kind), double[]> Placed = new Dictionary<(string, string, string), double[]>();
        public readonly Dictionary<string, double[]> PlacedByPurpose = new Dictionary<string, double[]>(), PlacedByWay = new Dictionary<string, double[]>(),
            LeftByKind = new Dictionary<string, double[]>(), PlacedP4 = new Dictionary<string, double[]>();
        public readonly Dictionary<(int Bucket, string Purpose), double[]> PlacedByBucket = new Dictionary<(int, string), double[]>();
        public readonly Dictionary<(int La, int Lo), double[]> PlacedGrid = new Dictionary<(int, int), double[]>();
        public readonly List<Dictionary<string, object>> PlacedPerRun = new List<Dictionary<string, object>>();
        public double MixCould, Mixed;
        public readonly Dictionary<(string Side, string Region, string Navy, string Kind), double[]> Presence = new Dictionary<(string, string, string, string), double[]>();
        public readonly Dictionary<(string Region, string Side), double[]> RegionShips = new Dictionary<(string, string), double[]>();
        public readonly Dictionary<int, int[]> CellDelta = new Dictionary<int, int[]>();
        public readonly Dictionary<string, int[]> BaseDelta = new Dictionary<string, int[]>();
        public readonly Dictionary<(int Period, int Side, int La, int Lo), double> Density = new Dictionary<(int, int, int, int), double>();
        public readonly Dictionary<(int Side, int La, int Lo), double[]> SinkGrid = new Dictionary<(int, int, int), double[]>();
        // Orders and operations: by kind ("lone|Intercept", "phase|Blockade") and by template: offered, accepted, completed, failed, declined,
        // lapsed, cancelled, still open, side points, promotion points, days from accepted to done (summed over the completed), handed down.
        public readonly Dictionary<string, double[]> OrdersByKind = new Dictionary<string, double[]>(), OperationsByTemplate = new Dictionary<string, double[]>(),
            OrdersByRegion = new Dictionary<string, double[]>();
        public readonly Dictionary<int, double[]> OrdersByBucket = new Dictionary<int, double[]>();
        public readonly int[] AliveAtMapStep = new int[MaxDays / MapStep + 1];
        public readonly double[] RunDaysInPeriod = new double[MaxDays / DensityDays + 1], RunDaysInBucket = new double[MaxDays / BucketDays + 1];
        public double RunDays;
    }

    private static void Add<TK>(Dictionary<TK, double[]> d, TK k, int size, params (int Index, double Value)[] adds)
    {
        if (!d.TryGetValue(k, out double[] v))
            d[k] = v = new double[size];
        foreach (var (i, value) in adds)
            v[i] += value;
    }

    private static int BinOf(double v) => (int)Math.Floor(v / Bin);

    public static void Aggregate()
    {
        if (Environment.GetEnvironmentVariable("DCM_STATS_AGG") != "1")
            return;
        string inDir = Environment.GetEnvironmentVariable("DCM_STATS_OUT"), outDir = Environment.GetEnvironmentVariable("DCM_STATS_AGG_OUT");
        Assert.True(inDir != null && Directory.Exists(inDir) && outDir != null, "DCM_STATS_OUT (the runs) and DCM_STATS_AGG_OUT set");
        Directory.CreateDirectory(outDir);
        var runs = new List<Run>();
        foreach (string metaFile in Directory.GetFiles(inDir, "*_meta.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            JObject meta = JObject.Parse(File.ReadAllText(metaFile));
            var run = new Run
            {
                Stem = metaFile.Substring(0, metaFile.Length - "_meta.json".Length), Meta = meta, Campaign = (string)meta["campaign"], Mode = (string)meta["mode"],
                Difficulty = (string)meta["difficulty"], Force = (string)meta["force"], Seed = (int)meta["seed"], Player = (string)meta["player"], DaysRun = (double)meta["days_run"],
            };
            run.Enemy = Sides.First(s => s != run.Player);
            runs.Add(run);
        }
        Console.WriteLine($"    {runs.Count} runs read from {inDir}");
        var cells = new SortedDictionary<string, CellAgg>(StringComparer.Ordinal);
        var statics = new Dictionary<string, Static>();
        var runRecords = new List<string>();
        var seriesByGroup = new SortedDictionary<string, SortedDictionary<string, List<(int Seed, Dictionary<string, object[]> Series)>>>(StringComparer.Ordinal);
        foreach (Run run in runs)
        {
            if (!statics.ContainsKey(run.Campaign))
                statics[run.Campaign] = Static.Load(inDir, run.Campaign);
            if (!cells.TryGetValue(run.Key, out CellAgg agg))
                cells[run.Key] = agg = new CellAgg();
            agg.Runs.Add(run);
            var record = new Dictionary<string, object>();
            Dictionary<string, object[]> series = One(run, agg, statics[run.Campaign], record);
            runRecords.Add(JsonConvert.SerializeObject(record, Formatting.None));
            if (!seriesByGroup.TryGetValue(run.Group, out var byCell))
                seriesByGroup[run.Group] = byCell = new SortedDictionary<string, List<(int, Dictionary<string, object[]>)>>(StringComparer.Ordinal);
            if (!byCell.TryGetValue(run.Cell, out var list))
                byCell[run.Cell] = list = new List<(int, Dictionary<string, object[]>)>();
            list.Add((run.Seed, series));
        }
        File.WriteAllText(Path.Combine(outDir, "runs.json"), "[\n" + string.Join(",\n", runRecords) + "\n]\n");
        foreach (var g in seriesByGroup)
        {
            var o = new Dictionary<string, object>
            {
                ["step"] = SeriesStep,
                ["cells"] = g.Value.ToDictionary(c => c.Key, c => (object)new Dictionary<string, object>
                {
                    ["seeds"] = c.Value.Select(r => r.Seed).ToArray(),
                    ["metrics"] = c.Value.SelectMany(r => r.Series.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal)
                        .ToDictionary(k => k, k => (object)c.Value.Select(r => r.Series.TryGetValue(k, out object[] v) ? v : null).ToArray()),
                }),
            };
            File.WriteAllText(Path.Combine(outDir, $"series_{g.Key}.json"), JsonConvert.SerializeObject(o, Formatting.None));
        }
        foreach (var kv in cells)
            WriteCell(outDir, kv.Key, kv.Value, statics[kv.Value.Runs[0].Campaign]);
        foreach (var kv in statics)
            File.WriteAllText(Path.Combine(outDir, $"static_{kv.Key}.json"), JsonConvert.SerializeObject(kv.Value.Json(), Formatting.None));
        // The index: what there is, for the page's filters.
        var index = new Dictionary<string, object>
        {
            ["generated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            ["runs"] = runs.Count,
            ["campaigns"] = statics.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new Dictionary<string, object>
            {
                ["id"] = s.Key, ["name"] = s.Value.Name, ["player"] = s.Value.Player, ["start"] = s.Value.Start, ["sides"] = s.Value.SideNames,
            }).ToList(),
            ["cells"] = cells.ToDictionary(c => c.Key, c => (object)c.Value.Runs.Count),
            ["series_step"] = SeriesStep, ["map_step"] = MapStep, ["density_days"] = DensityDays, ["bucket_days"] = BucketDays, ["bin"] = Bin, ["replay_step"] = ReplayStep,
        };
        File.WriteAllText(Path.Combine(outDir, "index.json"), JsonConvert.SerializeObject(index, Formatting.None));
        Summary(runs);
    }

    // The campaign's fixed things: the recorder's static files and the definition (names, who holds what at the start).
    private sealed class Static
    {
        public string Id, Name, Player, Start;
        public Dictionary<string, string> SideNames = new Dictionary<string, string>();
        public GeoBounds Bounds;
        public string[] Land;
        public readonly List<(double Lat, double Lon, int Side, string Front)> Cells = new List<(double, double, int, string)>();
        public readonly List<(string Id, string Name, string Kind, double Lat, double Lon, string Region, int Owner)> Bases = new List<(string, string, string, double, double, string, int)>();
        public readonly List<(string Id, double Lat, double Lon)> Regions = new List<(string, double, double)>();
        public readonly Dictionary<string, int> BaseIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        public static Static Load(string dir, string id)
        {
            CampaignDefinition def = GameMasterWorlds.Def(id);
            var s = new Static { Id = id, Name = def.name, Player = def.PlayerSide(null).id, Start = def.start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Bounds = def.bounds };
            foreach (SideDefinition side in def.sides)
                s.SideNames[side.id] = side.name;
            IUnitCatalog catalog = RatingsTests.CatalogOf(def.start.Year < 1980 ? 1972 : 1985);
            CampaignState state = StateFactory.Create(def, catalog, new StartOptions { NewRules = true });
            string land = Path.Combine(dir, $"static_{id}_land.txt");
            s.Land = File.Exists(land) ? File.ReadAllLines(land) : new string[0];
            Csv cells = Csv.Read(Path.Combine(dir, $"static_{id}_cells.csv"));
            foreach (string[] r in cells.Rows)
                s.Cells.Add((cells.D(r, "lat"), cells.D(r, "lon"), cells.S(r, "start_side") == "blue" ? 0 : cells.S(r, "start_side") == "red" ? 1 : 2, cells.S(r, "front")));
            Csv bases = Csv.Read(Path.Combine(dir, $"static_{id}_bases.csv"));
            foreach (string[] r in bases.Rows)
            {
                string owner = state.OwnerOf(bases.S(r, "id"));
                s.BaseIndex[bases.S(r, "id")] = s.Bases.Count;
                s.Bases.Add((bases.S(r, "id"), bases.S(r, "name"), bases.S(r, "kind"), bases.D(r, "lat"), bases.D(r, "lon"), bases.S(r, "region"), owner == "blue" ? 0 : owner == "red" ? 1 : 2));
            }
            Csv regions = Csv.Read(Path.Combine(dir, $"static_{id}_regions.csv"));
            foreach (string[] r in regions.Rows)
                s.Regions.Add((regions.S(r, "id"), regions.D(r, "lat"), regions.D(r, "lon")));
            return s;
        }

        public Dictionary<string, object> Json()
        {
            List<string> fronts = Cells.Select(c => c.Front).Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
            return new Dictionary<string, object>
            {
                ["id"] = Id, ["name"] = Name, ["player"] = Player, ["start"] = Start, ["sides"] = SideNames,
                ["bounds"] = new[] { Bounds.latMin, Bounds.latMax, Bounds.lonMin, Bounds.lonMax },
                ["land"] = Land,
                ["fronts"] = fronts,
                // lat, lon (hundredths of a degree), side at the start (0 blue, 1 red, 2 none), front index
                ["cells"] = Cells.Select(c => new[] { (int)Math.Round(c.Lat * 100), (int)Math.Round(c.Lon * 100), c.Side, fronts.IndexOf(c.Front) }).ToArray(),
                ["bases"] = Bases.Select(b => new object[] { b.Id, b.Name, b.Kind, Math.Round(b.Lat, 2), Math.Round(b.Lon, 2), b.Region, b.Owner }).ToArray(),
                ["regions"] = Regions.Select(r => new object[] { r.Id, r.Lat, r.Lon }).ToArray(),
            };
        }
    }

    // One run: its record (runs.json), its series, and what it adds to its setting.
    private static Dictionary<string, object[]> One(Run run, CellAgg agg, Static st, Dictionary<string, object> record)
    {
        JObject m = run.Meta;
        int last = run.LastDay, points = MaxDays / SeriesStep + 1;
        var series = new Dictionary<string, object[]>(StringComparer.Ordinal);
        void Put(string name, int day, double value)
        {
            if (day % SeriesStep != 0 || day > MaxDays)
                return;
            if (!series.TryGetValue(name, out object[] v))
                series[name] = v = new object[Math.Min(points, last / SeriesStep + 1)];
            if (day / SeriesStep < v.Length)
                v[day / SeriesStep] = N(value);
        }
        foreach (string k in new[] { "campaign", "seed", "mode", "difficulty", "force", "player", "days_run", "decided", "victor", "ended_by", "decided_day", "overrun", "tier",
                     "first_offer", "first_offer_day", "talks_day", "offers", "pressure_day", "will_end", "fights", "forced", "joins_refused", "promotions", "rank_end", "wall_min" })
            record[k] = m[k];
        record["id"] = Path.GetFileName(run.Stem);
        agg.RunDays += run.DaysRun;
        for (int s = 0; s < agg.AliveAtMapStep.Length; s++)
            if (s * MapStep <= last)
                agg.AliveAtMapStep[s]++;
        for (int p = 0; p < agg.RunDaysInPeriod.Length; p++)
            agg.RunDaysInPeriod[p] += Math.Max(0, Math.Min(run.DaysRun, (p + 1) * DensityDays) - p * DensityDays);
        for (int b = 0; b < agg.RunDaysInBucket.Length; b++)
            agg.RunDaysInBucket[b] += Math.Max(0, Math.Min(run.DaysRun, (b + 1) * BucketDays) - b * BucketDays);

        // days.csv: the openings harness's daily row.
        Csv days = Csv.Read(run.Stem + "_days.csv");
        string[] dayCols = { "will", "cells", "divs", "divstr", "bases", "ships_lost", "air_lost", "groups", "ships", "airframes", "transports" };
        var horizons = new Dictionary<string, Dictionary<string, object>>();
        foreach (string[] r in days.Rows)
        {
            int day = (int)days.D(r, "day");
            foreach (string side in Sides)
                foreach (string c in dayCols)
                    Put($"{side}.{c}", day, days.D(r, $"{side}_{c}"));
            Put("battles", day, days.D(r, "battles"));
            if (day == 0 || day == 30 || day == 60 || day == 90 || day == 120 || day == last)
                foreach (string side in Sides)
                    foreach (string c in dayCols)
                    {
                        if (!horizons.TryGetValue($"{side}.{c}", out var h))
                            horizons[$"{side}.{c}"] = h = new Dictionary<string, object>();
                        h[day == last ? "end" : "d" + day] = N(days.D(r, $"{side}_{c}"));
                        if (day == last && day <= 120 && day % 30 == 0)
                            h["d" + day] = h["end"];
                    }
        }
        record["at"] = horizons;

        // series.csv: the recorder's daily figures a side.
        Csv ser = Csv.Read(run.Stem + "_series.csv");
        string[] serCols = { "subs", "capitals", "ships_at_sea", "flights", "points", "renown", "lane_quality_mean", "lane_quality_min", "lanes_under_50", "tonnage", "merchants_sunk" };
        var merchants = new Dictionary<string, double>();
        foreach (string[] r in ser.Rows)
        {
            int day = (int)ser.D(r, "day");
            string side = ser.S(r, "side");
            foreach (string c in serCols)
                Put($"{side}.{c}", day, ser.D(r, c));
            merchants[side] = ser.D(r, "merchants_sunk");
            if (side == run.Player)
            {
                Put("gm.ship_cap", day, ser.D(r, "gm_ship_cap"));
                Put("gm.his_afloat", day, ser.D(r, "his_afloat"));
                Put("gm.air_cap", day, ser.D(r, "gm_air_cap"));
                Put("gm.his_land_aircraft", day, ser.D(r, "his_land_aircraft"));
                Put("war.battles", day, ser.D(r, "war_battles"));
                Put("war.won", day, ser.D(r, "war_won"));
                Put("war.lost", day, ser.D(r, "war_lost"));
                Put("war.strikes", day, ser.D(r, "war_strikes"));
            }
        }
        record["merchants_sunk"] = merchants.ToDictionary(k => k.Key, k => N(k.Value));

        // gm.csv: the game master's day (the counts are each day's own: summed here).
        Csv gm = Csv.Read(run.Stem + "_gm.csv");
        double placedShips = 0, leftShips = 0, placedGroups = 0, leftGroups = 0, goneOtherwise = 0;
        foreach (string[] r in gm.Rows.OrderBy(r => gm.D(r, "day")))
        {
            if (gm.S(r, "side") != run.Enemy)
                continue;
            int day = (int)gm.D(r, "day");
            placedShips += gm.D(r, "placed_ships");
            leftShips += gm.D(r, "left_ships");
            placedGroups += gm.D(r, "placed_groups");
            leftGroups += gm.D(r, "left_groups");
            goneOtherwise += gm.D(r, "gone_otherwise_ships");
            Put("gm.placed_ships", day, placedShips);
            Put("gm.left_ships", day, leftShips);
            Put("gm.placed_groups", day, placedGroups);
            Put("gm.gone_otherwise", day, goneOtherwise);
            Put("gm.cast_ships", day, gm.D(r, "cast_ships"));
        }
        record["gm"] = new Dictionary<string, object> { ["placed_groups"] = N(placedGroups), ["placed_ships"] = N(placedShips), ["left_groups"] = N(leftGroups), ["left_ships"] = N(leftShips), ["lost_or_gone"] = N(goneOtherwise) };

        // points.csv: the player's points.
        Csv pts = Csv.Read(run.Stem + "_points.csv");
        double earned = 0, spent = 0, shipsOrdered = 0, airOrdered = 0, shipsDelivered = 0, airDelivered = 0, battlePoints = 0;
        foreach (string[] r in pts.Rows.OrderBy(r => pts.D(r, "day")))
        {
            int day = (int)pts.D(r, "day");
            earned += pts.D(r, "earned");
            spent += pts.D(r, "spent");
            battlePoints += pts.D(r, "battle_points");
            shipsOrdered += pts.D(r, "ships_ordered");
            airOrdered += pts.D(r, "aircraft_ordered");
            shipsDelivered += pts.D(r, "ships_delivered");
            airDelivered += pts.D(r, "aircraft_delivered");
            Put("player.earned", day, earned);
            Put("player.spent", day, spent);
            Put("player.ships_delivered", day, shipsDelivered);
            Put("player.aircraft_delivered", day, airDelivered);
            Put("player.rank", day, pts.D(r, "rank"));
            Put("player.owed", day, pts.D(r, "owed"));
        }
        record["points"] = new Dictionary<string, object>
        {
            ["earned"] = N(earned), ["battle"] = N(battlePoints), ["spent"] = N(spent), ["ships_ordered"] = N(shipsOrdered), ["aircraft_ordered"] = N(airOrdered),
            ["ships_delivered"] = N(shipsDelivered), ["aircraft_delivered"] = N(airDelivered),
        };

        // fronts.csv: each front a day.
        Csv fr = Csv.Read(run.Stem + "_fronts.csv");
        foreach (string[] r in fr.Rows)
        {
            int day = (int)fr.D(r, "day");
            string f = fr.S(r, "front");
            double b = fr.D(r, "blue_cells"), d = fr.D(r, "red_cells");
            Put($"front.{f}.blue_share", day, b + d > 0 ? 100 * b / (b + d) : 0);
            foreach (string side in Sides)
            {
                Put($"front.{f}.{side}_divs", day, fr.D(r, $"{side}_divs"));
                Put($"front.{f}.{side}_divstr", day, fr.D(r, $"{side}_divstr"));
                Put($"front.{f}.{side}_supply", day, fr.D(r, $"{side}_supply"));
                Put($"front.{f}.{side}_org", day, fr.D(r, $"{side}_org"));
            }
        }

        // navy.csv: the ships afloat by navy.
        Csv navy = Csv.Read(run.Stem + "_navy.csv");
        foreach (string[] r in navy.Rows)
            Put($"navy.{navy.S(r, "side")}.{navy.S(r, "nation")}", (int)navy.D(r, "day"), navy.D(r, "ships"));

        // will.csv: the war will's changes by cause.
        Csv will = Csv.Read(run.Stem + "_will.csv");
        var willBy = Sides.ToDictionary(s => s, s => new SortedDictionary<string, double>(StringComparer.Ordinal));
        foreach (string[] r in will.Rows)
            if (willBy.TryGetValue(will.S(r, "side"), out var by))
                by[will.S(r, "kind")] = (by.TryGetValue(will.S(r, "kind"), out double v) ? v : 0) + will.D(r, "amount");
        record["will_by"] = willBy.ToDictionary(k => k.Key, k => k.Value.ToDictionary(x => x.Key, x => N(x.Value)));

        // events.csv: what happened, counted; the bases changing hands for the map.
        Csv ev = Csv.Read(run.Stem + "_events.csv");
        var counts = new SortedDictionary<string, double>(StringComparer.Ordinal);
        void Count(string k) => counts[k] = (counts.TryGetValue(k, out double v) ? v : 0) + 1;
        var baseChanges = new List<(double Day, string Base, int Side)>();
        foreach (string[] r in ev.Rows)
        {
            string kind = ev.S(r, "kind"), side = ev.S(r, "side"), detail = ev.S(r, "detail");
            switch (kind)
            {
                case "division_destroyed":
                case "city":
                case "front_won":
                case "pressure":
                case "offer":
                    Count($"{kind}.{side}");
                    break;
                case "base":
                    Count($"base_taken.{side}");
                    int open = detail.LastIndexOf('('), close = detail.LastIndexOf(')');
                    if (open >= 0 && close > open)
                        baseChanges.Add((ev.D(r, "day"), detail.Substring(open + 1, close - open - 1), side == "blue" ? 0 : 1));
                    break;
                case "landing":
                    Count($"landing.{side}");
                    break;
                case "landing_contact":
                    Count($"landing_contact.{side}");
                    break;
                default:
                    Count(kind);
                    break;
            }
        }
        record["events"] = counts.ToDictionary(k => k.Key, k => N(k.Value));
        foreach (var g in baseChanges.GroupBy(c => c.Base))
        {
            if (!st.BaseIndex.TryGetValue(g.Key, out int bi))
                continue;
            int start = st.Bases[bi].Owner;
            if (!agg.BaseDelta.TryGetValue(g.Key, out int[] delta))
                agg.BaseDelta[g.Key] = delta = new int[agg.AliveAtMapStep.Length];
            List<(double Day, string Base, int Side)> changes = g.OrderBy(c => c.Day).ToList();
            for (int s = 0; s < delta.Length && s * MapStep <= last; s++)
            {
                int owner = start;
                foreach (var c in changes)
                    if (c.Day <= s * MapStep)
                        owner = c.Side;
                delta[s] += (owner == 0 ? 1 : 0) - (start == 0 ? 1 : 0);
            }
        }

        // cells.csv: the land cells changing hands.
        Csv cellsCsv = Csv.Read(run.Stem + "_cells.csv");
        var cellChanges = new Dictionary<int, List<(double Day, int Side)>>();
        foreach (string[] r in cellsCsv.Rows)
        {
            int cell = (int)cellsCsv.D(r, "cell");
            if (!cellChanges.TryGetValue(cell, out var list))
                cellChanges[cell] = list = new List<(double, int)>();
            list.Add((cellsCsv.D(r, "day"), cellsCsv.S(r, "side") == "blue" ? 0 : 1));
        }
        foreach (var kv in cellChanges)
        {
            if (kv.Key < 0 || kv.Key >= st.Cells.Count)
                continue;
            int start = st.Cells[kv.Key].Side;
            if (!agg.CellDelta.TryGetValue(kv.Key, out int[] delta))
                agg.CellDelta[kv.Key] = delta = new int[agg.AliveAtMapStep.Length];
            int at = 0, owner = start;
            for (int s = 0; s < delta.Length && s * MapStep <= last; s++)
            {
                while (at < kv.Value.Count && kv.Value[at].Day <= s * MapStep)
                    owner = kv.Value[at++].Side;
                delta[s] += (owner == 0 ? 1 : 0) - (start == 0 ? 1 : 0);
            }
        }
        record["cells_changed"] = cellsCsv.Rows.Count;

        // battles.csv
        Csv bt = Csv.Read(run.Stem + "_battles.csv");
        string P = run.Player, E = run.Enemy;
        double nBattles = 0, won = 0, drawn = 0, lost = 0, strikes = 0, landings = 0, mine = 0, mineWon = 0, mineLost = 0, forcedN = 0;
        foreach (string[] r in bt.Rows)
        {
            string kind = bt.S(r, "kind"), outcome = bt.S(r, "outcome"), region = bt.S(r, "region");
            double day = bt.D(r, "day");
            bool strike = kind.EndsWith("strike", StringComparison.Ordinal);
            double v = outcome == "Victory" ? 1 : 0, l = outcome == "Defeat" ? 1 : 0, d = outcome == "Draw" ? 1 : 0;
            double ps = bt.D(r, P + "_ships_lost"), es = bt.D(r, E + "_ships_lost"), pa = bt.D(r, P + "_air_lost"), ea = bt.D(r, E + "_air_lost");
            var adds = new[] { (0, 1.0), (1, v), (2, d), (3, l), (4, ps), (5, es), (6, pa), (7, ea) };
            Add(agg.BattleByKind, kind, 8, adds);
            if (strike)
            {
                strikes++;
                continue;
            }
            nBattles++;
            won += v;
            drawn += d;
            lost += l;
            if (kind == "landing")
                landings++;
            if (bt.S(r, "forced").Length > 0)
                forcedN++;
            if (bt.S(r, "mine") == "1")
            {
                mine++;
                mineWon += v;
                mineLost += l;
            }
            Add(agg.BattleByRegion, region, 8, adds);
            Add(agg.BattleByBucket, (int)(day / BucketDays), 8, adds);
            Add(agg.BattleByRegionPeriod, (region, (int)(day / DensityDays)), 8, adds);
            if (bt.S(r, "lat").Length > 0)
                Add(agg.BattleGrid, ((int)(day / DensityDays), BinOf(bt.D(r, "lat")), BinOf(bt.D(r, "lon"))), 8, adds);
            foreach (string side in Sides)
                foreach (string part in bt.S(r, side + "_navies").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] kv = part.Split(':');
                    if (kv.Length == 2)
                        Add(agg.NavyMet, (region, side, kv[0]), 2, (0, 1), (1, Num(kv[1])));
                }
        }
        record["battles"] = new Dictionary<string, object>
        {
            ["n"] = N(nBattles), ["won"] = N(won), ["drawn"] = N(drawn), ["lost"] = N(lost), ["strikes"] = N(strikes), ["landings"] = N(landings),
            ["mine"] = N(mine), ["mine_won"] = N(mineWon), ["mine_lost"] = N(mineLost), ["forced"] = N(forcedN),
        };

        // placed.csv, left.csv: the game master's arrivals and leavers.
        Csv pl = Csv.Read(run.Stem + "_placed.csv");
        var perRun = new SortedDictionary<string, double>(StringComparer.Ordinal);
        double could = 0, mixed = 0;
        foreach (string[] r in pl.Rows)
        {
            if (pl.S(r, "side") != run.Enemy)
                continue;
            string region = pl.S(r, "region"), nation = pl.S(r, "nation").Length > 0 ? pl.S(r, "nation") : "(none)", kind = pl.S(r, "kind").Length > 0 ? pl.S(r, "kind") : "(none)";
            double ships = pl.D(r, "ships");
            Add(agg.Placed, (region, nation, kind), 2, (0, 1), (1, ships));
            Add(agg.PlacedByPurpose, pl.S(r, "purpose"), 2, (0, 1), (1, ships));
            Add(agg.PlacedByWay, pl.S(r, "way"), 2, (0, 1), (1, ships));
            if (pl.S(r, "p4").Length > 0)
                Add(agg.PlacedP4, pl.S(r, "p4"), 2, (0, 1), (1, ships));
            Add(agg.PlacedByBucket, ((int)(pl.D(r, "day") / BucketDays), pl.S(r, "purpose")), 2, (0, 1), (1, ships));
            if (pl.S(r, "lat").Length > 0)
                Add(agg.PlacedGrid, (BinOf(pl.D(r, "lat")), BinOf(pl.D(r, "lon"))), 2, (0, 1), (1, ships));
            perRun[$"{region}|{nation}"] = (perRun.TryGetValue($"{region}|{nation}", out double c) ? c : 0) + 1;
            if (ships >= 2 && kind != "submarine" && pl.S(r, "purpose") != "LandingShips" && pl.D(r, "subs") < ships)
            {
                could++;
                if (pl.S(r, "navies").Contains('+'))
                    mixed++;
            }
        }
        agg.MixCould += could;
        agg.Mixed += mixed;
        agg.PlacedPerRun.Add(new Dictionary<string, object> { ["seed"] = run.Seed, ["days"] = N(run.DaysRun), ["by"] = perRun.ToDictionary(k => k.Key, k => N(k.Value)) });
        record["placed_mixed"] = new[] { N(mixed), N(could) };
        Csv lf = Csv.Read(run.Stem + "_left.csv");
        foreach (string[] r in lf.Rows)
            Add(agg.LeftByKind, $"{lf.S(r, "kind")}{(lf.S(r, "beaten") == "1" ? " (beaten)" : "")}{(lf.S(r, "cast") == "1" ? ", cast" : ", starting")}{(lf.S(r, "at_sea") == "1" ? ", at sea" : ", in port")}",
                2, (0, 1), (1, lf.D(r, "ships")));

        // groups.csv: who is where, each day.
        Csv gr = Csv.Read(run.Stem + "_groups.csv");
        foreach (string[] r in gr.Rows)
        {
            string kind = gr.S(r, "kind");
            if (kind.EndsWith("convoy", StringComparison.Ordinal))
                continue;
            int day = (int)gr.D(r, "day");
            string side = gr.S(r, "side");
            double ships = gr.D(r, "ships");
            bool atSea = gr.S(r, "at_sea") == "1";
            Add(agg.Presence, (side, gr.S(r, "region"), gr.S(r, "navy").Length > 0 ? gr.S(r, "navy") : "?", kind), 4, (0, atSea ? 1 : 0), (1, atSea ? ships : 0), (2, 1), (3, ships));
            if (atSea)
            {
                var key = (day / DensityDays, side == "blue" ? 0 : 1, BinOf(gr.D(r, "lat")), BinOf(gr.D(r, "lon")));
                agg.Density[key] = (agg.Density.TryGetValue(key, out double v) ? v : 0) + ships;
            }
        }

        // regions.csv: the ships by sea region, every MapStep days.
        Csv rg = Csv.Read(run.Stem + "_regions.csv");
        foreach (string[] r in rg.Rows)
        {
            int day = (int)rg.D(r, "day");
            if (day % MapStep != 0 || day > MaxDays)
                continue;
            Add(agg.RegionShips, (rg.S(r, "region"), rg.S(r, "side")), agg.AliveAtMapStep.Length, (day / MapStep, rg.D(r, "ships")));
        }

        // orders.csv, operations.csv, opsdaily.csv: the Admiralty's orders and the staff's operations.
        static int StatusIx(string s) => s == "Completed" ? 2 : s == "Failed" ? 3 : s == "Declined" ? 4 : s == "Lapsed" ? 5 : s == "Cancelled" ? 6 : 7;
        Csv ord = Csv.Read(run.Stem + "_orders.csv");
        var lone = new double[12];
        var phase = new double[12];
        foreach (string[] r in ord.Rows)
        {
            bool isPhase = ord.S(r, "operation") != "0";
            // A phase never begun (its operation not taken, or ended before it) is no order given.
            if (isPhase && ord.S(r, "accepted") != "1")
                continue;
            int ix = StatusIx(ord.S(r, "status"));
            double took = ix == 2 && ord.S(r, "active_day").Length > 0 && ord.S(r, "end_day").Length > 0 ? ord.D(r, "end_day") - ord.D(r, "active_day") : 0;
            var adds = new[] { (0, 1.0), (1, ord.D(r, "accepted")), (ix, 1.0), (8, ord.D(r, "points")), (9, ord.D(r, "career_points")), (10, took), (11, ord.D(r, "handed")) };
            Add(agg.OrdersByKind, $"{(isPhase ? "phase" : "lone")}|{ord.S(r, "kind")}", 12, adds);
            foreach (var (i, v) in adds)
                (isPhase ? phase : lone)[i] += v;
            if (!isPhase && ord.S(r, "accepted") == "1")
            {
                Add(agg.OrdersByRegion, ord.S(r, "region"), 12, adds);
                Add(agg.OrdersByBucket, (int)(ord.D(r, "seen_day") / BucketDays), 12, adds);
            }
        }
        Csv opsCsv = Csv.Read(run.Stem + "_operations.csv");
        var ops = new double[12];
        foreach (string[] r in opsCsv.Rows)
        {
            int ix = StatusIx(opsCsv.S(r, "status"));
            double took = ix == 2 && opsCsv.S(r, "active_day").Length > 0 && opsCsv.S(r, "end_day").Length > 0 ? opsCsv.D(r, "end_day") - opsCsv.D(r, "active_day") : 0;
            var adds = new[] { (0, 1.0), (1, opsCsv.D(r, "accepted")), (ix, 1.0), (8, opsCsv.D(r, "points")), (9, opsCsv.D(r, "career_points")), (10, took), (11, opsCsv.D(r, "handed")) };
            Add(agg.OperationsByTemplate, opsCsv.S(r, "template"), 12, adds);
            foreach (var (i, v) in adds)
                ops[i] += v;
        }
        record["ops"] = new Dictionary<string, object> { ["orders"] = lone.Select(N).ToArray(), ["phases"] = phase.Select(N).ToArray(), ["operations"] = ops.Select(N).ToArray() };
        Csv od = Csv.Read(run.Stem + "_opsdaily.csv");
        foreach (string[] r in od.Rows)
        {
            int day = (int)od.D(r, "day");
            foreach (string c in new[] { "orders_active", "operations_active", "orders_done", "orders_failed", "orders_declined", "orders_lapsed", "orders_cancelled", "operations_done",
                         "operations_failed", "order_points", "promotion_points", "direct_groups", "strikes_flown", "fronts_supported", "detailed", "handed_down" })
                Put($"ops.{c}", day, od.D(r, c));
        }

        // sinkings.csv: the merchants sunk on the lanes.
        Csv sk = Csv.Read(run.Stem + "_sinkings.csv");
        foreach (string[] r in sk.Rows)
            Add(agg.SinkGrid, (sk.S(r, "side") == "blue" ? 0 : 1, BinOf(sk.D(r, "lat")), BinOf(sk.D(r, "lon"))), 3, (0, 1), (1, sk.D(r, "merchants")), (2, sk.D(r, "tonnes")));
        return series;
    }

    private static void WriteCell(string outDir, string key, CellAgg a, Static st)
    {
        int n = a.Runs.Count;
        Run first = a.Runs.OrderBy(r => r.Seed).First();
        object[] Vec(double[] v) => v.Select(N).ToArray();
        // The battles and the game master, a file a setting.
        var o = new Dictionary<string, object>
        {
            ["key"] = key, ["runs"] = n, ["run_days"] = N(a.RunDays), ["player"] = first.Player,
            ["run_days_in_bucket"] = Vec(a.RunDaysInBucket),
            // n, won, drawn, lost (the player's), the player's ships lost, the enemy's, the player's aircraft lost, the enemy's: sums over the runs
            ["battles_by_region"] = a.BattleByRegion.OrderByDescending(k => k.Value[0]).ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["battles_by_kind"] = a.BattleByKind.ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["battles_by_bucket"] = a.BattleByBucket.OrderBy(k => k.Key).Select(k => new object[] { k.Key }.Concat(Vec(k.Value)).ToArray()).ToArray(),
            // region, 30-day period, then the same sums
            ["battles_by_region_period"] = a.BattleByRegionPeriod.OrderBy(k => k.Key.Region, StringComparer.Ordinal).ThenBy(k => k.Key.Period)
                .Select(k => new object[] { k.Key.Region, k.Key.Period }.Concat(Vec(k.Value)).ToArray()).ToArray(),
            ["run_days_in_period"] = Vec(a.RunDaysInPeriod),
            // offered, accepted, completed, failed, declined, lapsed, cancelled, open, side points, promotion points, days to done (summed), handed down
            ["orders_by_kind"] = a.OrdersByKind.OrderByDescending(k => k.Value[0]).ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["operations_by_template"] = a.OperationsByTemplate.OrderByDescending(k => k.Value[0]).ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["orders_by_region"] = a.OrdersByRegion.OrderByDescending(k => k.Value[0]).ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["orders_by_bucket"] = a.OrdersByBucket.OrderBy(k => k.Key).Select(k => new object[] { k.Key }.Concat(Vec(k.Value)).ToArray()).ToArray(),
            // region, side, navy, battles it was in, its ships in them
            ["navy_met"] = a.NavyMet.OrderBy(k => k.Key.Region, StringComparer.Ordinal).Select(k => new object[] { k.Key.Region, k.Key.Side, k.Key.Navy, N(k.Value[0]), N(k.Value[1]) }).ToArray(),
            // region, nation, kind, groups, ships
            ["placed"] = a.Placed.OrderByDescending(k => k.Value[0]).Select(k => new object[] { k.Key.Region, k.Key.Nation, k.Key.Kind, N(k.Value[0]), N(k.Value[1]) }).ToArray(),
            ["placed_by_purpose"] = a.PlacedByPurpose.ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["placed_by_way"] = a.PlacedByWay.ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["placed_p4"] = a.PlacedP4.ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            ["placed_by_bucket"] = a.PlacedByBucket.OrderBy(k => k.Key.Bucket).Select(k => new object[] { k.Key.Bucket, k.Key.Purpose, N(k.Value[0]), N(k.Value[1]) }).ToArray(),
            ["placed_per_run"] = a.PlacedPerRun,
            ["mixed"] = new[] { N(a.Mixed), N(a.MixCould) },
            ["left_by_kind"] = a.LeftByKind.OrderByDescending(k => k.Value[0]).ToDictionary(k => k.Key, k => (object)Vec(k.Value)),
            // side, region, navy, kind, group-days at sea, ship-days at sea, group-days in all, ship-days in all
            ["presence"] = a.Presence.OrderBy(k => k.Key.Side, StringComparer.Ordinal).ThenBy(k => k.Key.Region, StringComparer.Ordinal)
                .Select(k => new object[] { k.Key.Side, k.Key.Region, k.Key.Navy, k.Key.Kind }.Concat(Vec(k.Value)).ToArray()).ToArray(),
        };
        File.WriteAllText(Path.Combine(outDir, $"cell_{key}.json"), JsonConvert.SerializeObject(o, Formatting.None));

        // The map's layers.
        int steps = a.AliveAtMapStep.Length;
        object[] Pct(int[] delta, bool startBlue) => Enumerable.Range(0, steps).Select(s =>
            a.AliveAtMapStep[s] == 0 ? null : (object)(int)Math.Round(100.0 * (a.AliveAtMapStep[s] * (startBlue ? 1 : 0) + delta[s]) / a.AliveAtMapStep[s])).ToArray();
        var map = new Dictionary<string, object>
        {
            ["key"] = key, ["runs"] = n, ["alive"] = a.AliveAtMapStep,
            ["run_days_in_period"] = Vec(a.RunDaysInPeriod),
            // a cell that changed hands in a run: its index, then the share of the runs still going in which blue holds it, a step each
            // (as text, a character a step: 0-9 and a for 0 to 100 % in tenths, - once no run is still going)
            ["cells"] = a.CellDelta.OrderBy(k => k.Key).Select(k => k.Key).ToArray(),
            ["cells_blue"] = a.CellDelta.OrderBy(k => k.Key).Select(k => string.Concat(Pct(k.Value, st.Cells[k.Key].Side == 0)
                .Select(p => p == null ? "-" : "0123456789a".Substring((int)Math.Round((int)p / 10.0), 1)))).ToArray(),
            ["bases"] = a.BaseDelta.Where(k => st.BaseIndex.ContainsKey(k.Key)).OrderBy(k => k.Key, StringComparer.Ordinal)
                .Select(k => new object[] { st.BaseIndex[k.Key] }.Concat(Pct(k.Value, st.Bases[st.BaseIndex[k.Key]].Owner == 0)).ToArray()).ToArray(),
            // period, side (0 blue), lat bin, lon bin, ship-days at sea
            ["density"] = a.Density.Where(k => k.Value > 0).OrderBy(k => k.Key.Period).Select(k => new object[] { k.Key.Period, k.Key.Side, k.Key.La, k.Key.Lo, N(k.Value) }).ToArray(),
            // period, lat bin, lon bin, then the battle sums (n, won, drawn, lost, ships lost: player's, enemy's, aircraft: player's, enemy's)
            ["battles"] = a.BattleGrid.OrderBy(k => k.Key.Period).Select(k => new object[] { k.Key.Period, k.Key.La, k.Key.Lo }.Concat(Vec(k.Value)).ToArray()).ToArray(),
            // side whose merchants (0 blue), lat bin, lon bin, attacks, merchants, tonnes
            ["sinkings"] = a.SinkGrid.Select(k => new object[] { k.Key.Side, k.Key.La, k.Key.Lo }.Concat(Vec(k.Value)).ToArray()).ToArray(),
            // lat bin, lon bin, groups, ships
            ["placed"] = a.PlacedGrid.Select(k => new object[] { k.Key.La, k.Key.Lo, N(k.Value[0]), N(k.Value[1]) }).ToArray(),
            // region, side, the mean ships there a step
            ["region_ships"] = a.RegionShips.OrderBy(k => k.Key.Region, StringComparer.Ordinal).Select(k => new object[] { k.Key.Region, k.Key.Side }
                .Concat(Enumerable.Range(0, steps).Select(s => a.AliveAtMapStep[s] == 0 ? null : N(k.Value[s] / a.AliveAtMapStep[s]))).ToArray()).ToArray(),
        };
        File.WriteAllText(Path.Combine(outDir, $"map_{key}.json"), JsonConvert.SerializeObject(map, Formatting.None));

        // One war to replay: the lowest seed's.
        Csv gr = Csv.Read(first.Stem + "_groups.csv");
        var kinds = new List<string>();
        var navies = new List<string>();
        int Ix(List<string> list, string v)
        {
            int i = list.IndexOf(v);
            if (i < 0)
            {
                list.Add(v);
                i = list.Count - 1;
            }
            return i;
        }
        var frames = new SortedDictionary<int, List<object[]>>();
        foreach (string[] r in gr.Rows)
        {
            int day = (int)gr.D(r, "day");
            if (day % ReplayStep != 0)
                continue;
            if (!frames.TryGetValue(day, out var list))
                frames[day] = list = new List<object[]>();
            list.Add(new object[] { gr.S(r, "side") == "blue" ? 0 : 1, Ix(kinds, gr.S(r, "kind")), Ix(navies, gr.S(r, "navy")), (int)gr.D(r, "ships"), gr.S(r, "at_sea") == "1" ? 1 : 0,
                N(Math.Round(gr.D(r, "lat"), 1)), N(Math.Round(gr.D(r, "lon"), 1)), gr.S(r, "mine") == "1" ? 1 : 0 });
        }
        Csv bt = Csv.Read(first.Stem + "_battles.csv");
        Csv ev = Csv.Read(first.Stem + "_events.csv");
        Csv cc = Csv.Read(first.Stem + "_cells.csv");
        Csv dd = Csv.Read(first.Stem + "_days.csv");
        var replay = new Dictionary<string, object>
        {
            ["key"] = key, ["seed"] = first.Seed, ["days"] = N(first.DaysRun), ["victor"] = first.Meta["victor"], ["ended_by"] = first.Meta["ended_by"], ["step"] = ReplayStep,
            ["kinds"] = kinds, ["navies"] = navies,
            // a frame: day, then its groups (side, kind, navy, ships, at sea, lat, lon, the player's own command)
            ["frames"] = frames.Select(f => new object[] { f.Key, f.Value }).ToArray(),
            // day, lat, lon, kind, outcome (the player's), ships lost: player's, enemy's
            ["battles"] = bt.Rows.Where(r => bt.S(r, "lat").Length > 0).Select(r => new object[] { N(Math.Round(bt.D(r, "day"), 1)), N(Math.Round(bt.D(r, "lat"), 1)), N(Math.Round(bt.D(r, "lon"), 1)),
                bt.S(r, "kind"), bt.S(r, "outcome").Substring(0, 1), (int)bt.D(r, first.Player + "_ships_lost"), (int)bt.D(r, first.Enemy + "_ships_lost") }).ToArray(),
            // day, base index, the side that holds it now
            ["bases"] = ev.Rows.Where(r => ev.S(r, "kind") == "base").Select(r =>
            {
                string detail = ev.S(r, "detail");
                int open = detail.LastIndexOf('('), close = detail.LastIndexOf(')');
                string id = open >= 0 && close > open ? detail.Substring(open + 1, close - open - 1) : "";
                return new object[] { N(Math.Round(ev.D(r, "day"), 1)), st.BaseIndex.TryGetValue(id, out int bi) ? bi : -1, ev.S(r, "side") == "blue" ? 0 : 1 };
            }).ToArray(),
            ["events"] = ev.Rows.Where(r => ev.S(r, "kind") is "city" or "front_won" or "landing" or "war_decided" or "talks" or "pressure" or "offer")
                .Select(r => new object[] { N(Math.Round(ev.D(r, "day"), 1)), ev.S(r, "kind"), ev.S(r, "side"), ev.S(r, "what"), ev.S(r, "detail") }).ToArray(),
            // day, cell, side
            ["cells"] = cc.Rows.Select(r => new object[] { N(Math.Round(cc.D(r, "day"), 1)), (int)cc.D(r, "cell"), cc.S(r, "side") == "blue" ? 0 : 1 }).ToArray(),
            ["will"] = dd.Rows.Select(r => new object[] { (int)dd.D(r, "day"), N(dd.D(r, "blue_will")), N(dd.D(r, "red_will")) }).ToArray(),
        };
        File.WriteAllText(Path.Combine(outDir, $"replay_{key}.json"), JsonConvert.SerializeObject(replay, Formatting.None));
    }

    // The headline table, printed.
    private static void Summary(List<Run> runs)
    {
        Console.WriteLine("    setting: n | player wins / enemy wins / undecided | median days to the end (min-max) | player's ships lost, enemy's (medians)");
        foreach (var g in runs.GroupBy(r => r.Key).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            List<Run> list = g.ToList();
            int pw = list.Count(r => (string)r.Meta["victor"] == r.Player), ew = list.Count(r => (string)r.Meta["victor"] == r.Enemy);
            List<double> d = list.Select(r => r.DaysRun).OrderBy(v => v).ToList();
            double Med(IEnumerable<double> v)
            {
                List<double> s = v.OrderBy(x => x).ToList();
                return s.Count == 0 ? 0 : s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
            }
            double Last(Run r, string col)
            {
                Csv days = Csv.Read(r.Stem + "_days.csv");
                return days.Rows.Count == 0 ? 0 : days.D(days.Rows[days.Rows.Count - 1], col);
            }
            Console.WriteLine($"    {g.Key}: {list.Count} | {pw} / {ew} / {list.Count - pw - ew} | {Med(d):0} ({d.First():0}-{d.Last():0}) | "
                              + $"{Med(list.Select(r => Last(r, r.Player + "_ships_lost"))):0}, {Med(list.Select(r => Last(r, r.Enemy + "_ships_lost"))):0}");
        }
    }
}
