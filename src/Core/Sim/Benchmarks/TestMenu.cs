using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim.Benchmarking;

// (0.26, auto-resolve test menu) The last item of
// package 0: the cheats/test panel's second tab (UI/Cheats/ResolveTestsViewModel) fights auto-resolve test battles, worked out here, free of
// Noesis, so that it is tested:
// - the scenarios (Entries): (a) every case of the approved benchmarks (Benchmarks.All) with its approved ranges and pending marks, each on
//   the game's own data for its year (new UnitCatalog(year), no campaign changes, exactly like the scoreboard: the caller's
//   `yearCatalog`); (b) the AI dev battles (TestBattles.Scenarios), staged as for play on a throwaway COPY of the campaign (TestBattles.Build)
//   and auto-resolved instead of played; (c) four big mixed battles (BigBattles) of the running campaign's units, no ranges. The AI dev and
//   big battles are fought on the running campaign's catalogue; nothing of any test reaches the campaign (a benchmark or big battle is a plan
//   of its own, an AI dev battle the copy's);
// - the options (TestOptions, picked in the menu): the side you command (as the scenario, or blue or red: a benchmark's or big battle's plan with its
//   player and enemy sides exchanged, an AI dev battle's own side swap, TestScenario.WithPlayer); the weather (as the scenario, Calm, Moderate
//   sea state 4, Rough sea state 6 with rain, Typhoon sea state 8); the start (a benchmark's approved start or 200/100/60/40/25/12 nm,
//   BenchCase.BuildAt; an AI dev or big battle's: the distance from your group to the nearest enemy group, every enemy group moved by the
//   same amount, MoveEnemy); EMCON for your side's ships (as the scenario, Silent: radars off from the start and the player's order holding
//   as in the viewer, ViewerOrders.Radars; Radiating);
// - a run (PreparedTest): Watch fights one seed in the battle viewer (Watch; its action report, Report), Run 1,000 times fights seeds 0-999
//   over frames (TestRunWork, about FrameBudgetMs a frame) into a statistics screen (TestStats): a benchmark's metrics as the scoreboard
//   measures them (MetricTally) with value, approved range and PASS / FAIL / PENDING, exactly the scoreboard's on an unchanged set-up (a
//   change of side alone stays judged); with the weather, the start or EMCON changed, the same values "in range" / "out of range" under
//   the banner "Set-up changed: ranges for reference"; every scenario's losses per side (SideTally), the big battles' only figures.
internal enum TestKind
{
    Benchmark,
    AiBattle,
    BigBattle,
}

internal enum TestWeather
{
    Scenario,
    Calm,
    Moderate,
    Rough,
    Typhoon,
}

internal enum TestEmcon
{
    Scenario,
    Silent,
    Radiating,
}

// The options chosen before a run; the defaults are the scenario's own set-up.
internal sealed class TestOptions
{
    // The side the player commands (null: the scenario's).
    public string PlayerSide;
    public TestWeather Weather;
    // The start in nm (null: the scenario's).
    public double? StartNm;
    public TestEmcon Emcon;
}

// A scenario of the menu.
internal sealed class TestEntry
{
    public TestKind Kind;
    public string Id, Title, Detail;
    public Benchmark Bench;
    public BenchCase Case;
    public TestScenario Scenario;
    public BigBattle Big;
}

// A scenario prepared with its options: the plan (and, for a benchmark with a mean in points, the plan with the sides swapped, measured
// "after the swap" as on the scoreboard), the catalogue it is fought on, the bands, whether its set-up is the approved one (Judged) and
// what changed (Changes), the copy of the campaign it was staged on (an AI dev battle's), or why it can't be (Refused).
internal sealed class PreparedTest
{
    public TestEntry Entry;
    public TestOptions Options;
    public BattlePlan Plan, Swapped;
    public IUnitCatalog Catalog;
    public int FirstBand, Bands = AutoResolve.Rounds;
    public bool Launch = true;
    // EMCON Silent: the player's ships' radars off from the start and held (the viewer's order before the first band).
    public bool HoldSilent;
    // The set-up as approved (a benchmark's: weather, start and EMCON its own; the side may change): its metrics judged PASS / FAIL.
    public bool Judged;
    public readonly List<string> Changes = new List<string>();
    // The nearest enemy group's distance from your group as the scenario has it (nm; null: an air fight without places).
    public double? ScenarioStartNm;
    public CampaignSim Copy;
    public DateTime At;
    public string Refused;
    public readonly List<string> Notes = new List<string>();
    // The campaign's names of the sides (blue, red), when there is a campaign.
    public readonly Dictionary<string, string> SideNames = new Dictionary<string, string>();

    public string Title => Entry.Kind == TestKind.Benchmark ? $"{Entry.Case.Id}: {Entry.Case.Title}" : Entry.Title;
    public string SideName(string id) => SideNames.TryGetValue(id, out string name) ? $"{name} ({id})" : id;

    // One seed fought to its end as the menu fights it: an approved benchmark exactly as the scoreboard (BenchmarkScoring.Resolve's bands);
    // EMCON Silent through the viewer's run with the player's radars ordered off on its first picture (WeaponExchange.Start; with no order it
    // is Resolve).
    public AutoResolve.Outcome Resolve(BattlePlan plan, int seed)
    {
        if (!HoldSilent)
            return AutoResolve.Resolve(plan, Catalog, seed, firstBand: FirstBand, bands: Bands, launch: Launch);
        var orders = new ViewerOrders();
        ExchangeSteps steps = WeaponExchange.Start(plan, Catalog, seed, orders, FirstBand, Bands, Launch);
        Silence(orders, steps.Next());
        return steps.Finish();
    }

    public AutoResolve.Outcome Resolve(int seed) => Resolve(Plan, seed);

    // Watched in the battle viewer: the run frame by frame (its orders the player's, EMCON Silent given as the first picture's), and the
    // viewer's model of it. Nothing applies it anywhere: the caller shows Report at its end.
    public (ExchangeSteps Steps, BattleViewer Viewer) Watch(int seed)
    {
        var orders = new ViewerOrders();
        ExchangeSteps steps = WeaponExchange.Start(Plan, Catalog, seed, orders, FirstBand, Bands, Launch);
        var viewer = new BattleViewer(steps, Plan, Catalog, null);
        if (HoldSilent)
            Silence(orders, viewer.Current);
        return (steps, viewer);
    }

    // The player's ships' rows ordered silent before the first band (held until he switches them on: Unit.HeldSilent).
    private static void Silence(ViewerOrders orders, BandFrame first)
    {
        foreach (string row in first.Units.Where(u => u.Ours && u.Kind == BattleUnitKind.Ship).Select(u => u.Row).Distinct())
            orders.Radars(row, false);
    }

    // The watched battle's action report, as an auto-resolved battle's (Scoring.Report and its event log, BattleLogs.Store), without the
    // fog (a test shows what it fought), never kept anywhere.
    public BattleReport Report(AutoResolve.Outcome outcome)
    {
        // (A benchmark's units have no group name: their side's, for the report's columns.)
        foreach (BattleUnit unit in Plan.Units.Where(u => u.GroupName == null))
            unit.GroupName = unit.SideId == Plan.Engagement.PlayerSideId ? "Your force" : "Enemy force";
        BattleReport report = Scoring.Report(Plan, outcome.Destroyed, outcome.Hours, Catalog, $"Auto-resolve test: {Title}", autoResolved: true,
                                             airWingLost: outcome.AirWingLost.Select(l => (l.SideId, l.UnitIni)).ToList());
        report.At = At;
        // (A test earns nothing: no points or renown shown as if applied.)
        foreach (SideResult side in report.Sides.Values)
            side.Points = side.Renown = 0;
        report.Log = BattleLogs.Store(outcome.Log, Plan, Catalog, null);
        return report;
    }
}

internal static class TestMenu
{
    public static readonly double[] Starts = { 200, 100, 60, 40, 25, 12 };
    // A group moved in no nearer than this to your group.
    public const double NearestNm = 1;

    // Every scenario of the menu: the benchmarks' cases, the AI dev battles, the big battles.
    public static List<TestEntry> Entries()
    {
        var entries = new List<TestEntry>();
        foreach (Benchmark bench in Benchmarks.All())
            foreach (BenchCase c in bench.Cases)
                entries.Add(new TestEntry { Kind = TestKind.Benchmark, Id = c.Id, Title = $"{c.Id}  {bench.Title}", Detail = c.Title, Bench = bench, Case = c });
        foreach (TestScenario s in TestBattles.Scenarios)
            entries.Add(new TestEntry { Kind = TestKind.AiBattle, Id = s.Id, Title = s.Title, Scenario = s });
        foreach (BigBattle b in BigBattles.All)
            entries.Add(new TestEntry { Kind = TestKind.BigBattle, Id = b.Id, Title = b.Title, Detail = b.Detail, Big = b });
        return entries;
    }

    // A benchmark's approved ranges, a line each: its metric, its range, PENDING with why, "N/A until step N", its note.
    public static List<string> Ranges(BenchCase c) =>
        c.Metrics.Select(m => !m.Measured ? $"{m.Name}: {m.Range} ({(m.Step > 0 ? $"N/A until step {m.Step}" : "N/A")})"
                                : $"{m.Name}: {m.Range}{(m.Pending != null ? $" (PENDING: {m.Pending})" : "")}").ToList();

    public static string Words(TestWeather weather) => weather switch
    {
        TestWeather.Calm => "Calm (sea state 1, clear)",
        TestWeather.Moderate => "Moderate (sea state 4)",
        TestWeather.Rough => "Rough (sea state 6, rain)",
        TestWeather.Typhoon => "Typhoon (sea state 8)",
        _ => "As the scenario",
    };

    public static string Words(TestEmcon emcon) => emcon switch
    {
        TestEmcon.Silent => "Silent (your order holds)",
        TestEmcon.Radiating => "Radiating",
        _ => "As the scenario",
    };

    // The weather of a choice (null: the scenario's). Rough is benchmark D3a's, Typhoon D3b's.
    public static BattleWeather WeatherOf(TestWeather weather) => weather switch
    {
        TestWeather.Calm => new BattleWeather { SeaState = 1, Clouds = "Clear", WindFrom = "N", WindKnots = 4 },
        TestWeather.Moderate => new BattleWeather { SeaState = 4, Clouds = "Broken", WindFrom = "NE", WindKnots = 18 },
        TestWeather.Rough => new BattleWeather { SeaState = 6, Rain = true, Clouds = "Overcast", WindFrom = "NE", WindKnots = 30 },
        TestWeather.Typhoon => new BattleWeather { SeaState = 8, Typhoon = true, Rain = true, Thunderstorm = true, Clouds = "Overcast", WindFrom = "NE", WindKnots = 65 },
        _ => null,
    };

    // The scenario prepared with the options. `live`: the running campaign (read only; the AI dev battles are staged on a copy of it, the
    // big battles take its units and catalogue; null in tests of the benchmarks); `yearCatalog`: the game's own data for a year, the
    // benchmarks' catalogue. Refused says why it can't be (an AI dev or big battle the campaign hasn't the units for). Anything unexpected
    // throws (the caller logs it and tells the player).
    public static PreparedTest Prepare(TestEntry entry, TestOptions options, CampaignSim live, Func<int, IUnitCatalog> yearCatalog)
    {
        options = options ?? new TestOptions();
        var test = new PreparedTest { Entry = entry, Options = options, At = live?.State.Now ?? new DateTime(1985, 6, 1) };
        if (live != null)
            foreach (SideDefinition side in live.State.Definition.sides)
                test.SideNames[side.id] = side.name;
        switch (entry.Kind)
        {
            case TestKind.Benchmark:
                PrepareBenchmark(test, entry.Case, options, yearCatalog);
                break;
            case TestKind.AiBattle:
                if (live == null)
                    return Refuse(test, "no campaign is running");
                TestScenario scenario = options.PlayerSide != null ? entry.Scenario.WithPlayer(options.PlayerSide) : entry.Scenario;
                TestBattle battle = TestBattles.Build(live, scenario, night: false);
                if (battle.Refused != null)
                    return Refuse(test, battle.Refused);
                test.Copy = battle.Sim;
                test.Plan = battle.Plan;
                test.Catalog = battle.Sim.Catalog;
                test.At = battle.Plan.Engagement.At;
                test.Notes.AddRange(battle.Notes);
                Staged(test, options);
                break;
            case TestKind.BigBattle:
                if (live == null)
                    return Refuse(test, "no campaign is running");
                test.Plan = BigBattles.Build(entry.Big, live.State.Definition, live.Catalog, test.At, out string refused);
                if (refused != null)
                    return Refuse(test, refused);
                test.Catalog = live.Catalog;
                if (options.PlayerSide != null && options.PlayerSide != test.Plan.Engagement.PlayerSideId)
                    Exchange(test.Plan);
                Staged(test, options);
                break;
        }
        return test;
    }

    private static PreparedTest Refuse(PreparedTest test, string why)
    {
        test.Refused = why;
        return test;
    }

    private static void PrepareBenchmark(PreparedTest test, BenchCase c, TestOptions options, Func<int, IUnitCatalog> yearCatalog)
    {
        test.Catalog = yearCatalog(c.Year);
        test.Launch = c.Launch;
        bool moved = options.StartNm is double nm && c.StartNm is double approved && Math.Abs(nm - approved) > 1e-9;
        BattlePlan Build() => moved ? c.BuildAt(test.Catalog, options.StartNm.Value) : c.Build(test.Catalog);
        test.Plan = Build();
        test.FirstBand = moved ? BenchCase.FirstBandAt(options.StartNm.Value) : c.FirstBand;
        (test.FirstBand, test.Bands) = BenchmarkScoring.Bands(test.Plan, test.FirstBand);
        test.ScenarioStartNm = c.StartNm;
        if (moved)
            test.Changes.Add($"start {options.StartNm:0} nm (approved {c.StartNm:0})");
        // (A case placed by its own build, not StartAt (S1c: the raid from its field 300 nm off): the other side moved as
        // an AI dev or big battle's is, the nearest of it that far from the player's first unit (MoveEnemy); not judged then.)
        if (c.StartNm == null && options.StartNm is double at && NearestEnemyNm(test.Plan) is double was)
        {
            test.ScenarioStartNm = was;
            if (Math.Abs(at - was) > 0.5)
            {
                MoveEnemy(test.Plan, at);
                test.Changes.Add($"start {at:0} nm (approved {was:0})");
            }
        }
        // (The side you command: the plan's sides exchanged, as the scoreboard's I6 swap; still judged.)
        if (options.PlayerSide != null && options.PlayerSide != test.Plan.Engagement.PlayerSideId)
            Exchange(test.Plan);
        ApplyWeatherAndEmcon(test, test.Plan, options);
        test.Judged = test.Changes.Count == 0;
        // (A mean in points measured after the swap too, as on the scoreboard: the plan built anew, the sides the other way round and the
        // units listed in reverse (BenchmarkRunner.Score's I6). Only on the approved set-up, where the scoreboard shows that line.)
        if (test.Judged && c.Metrics.Any(m => m.Measured && m.InPoints))
        {
            BattlePlan swapped = Build();
            swapped.Engagement.PlayerSideId = test.Plan.Engagement.EnemySideId;
            swapped.Engagement.EnemySideId = test.Plan.Engagement.PlayerSideId;
            swapped.Units.Reverse();
            test.Swapped = swapped;
        }
    }

    // An AI dev or big battle (a plan with places): the start, the weather and EMCON.
    private static void Staged(PreparedTest test, TestOptions options)
    {
        (test.FirstBand, test.Bands) = (0, AutoResolve.Rounds);
        test.ScenarioStartNm = NearestEnemyNm(test.Plan);
        if (options.StartNm is double nm && test.ScenarioStartNm is double was && Math.Abs(nm - was) > 0.5)
        {
            MoveEnemy(test.Plan, nm);
            test.Changes.Add($"start {nm:0} nm (the scenario's {was:0})");
        }
        ApplyWeatherAndEmcon(test, test.Plan, options);
        test.Judged = false;
    }

    // The plan's player and enemy sides exchanged (the side you command).
    private static void Exchange(BattlePlan plan)
    {
        string player = plan.Engagement.PlayerSideId;
        plan.Engagement.PlayerSideId = plan.Engagement.EnemySideId;
        plan.Engagement.EnemySideId = player;
    }

    private static void ApplyWeatherAndEmcon(PreparedTest test, BattlePlan plan, TestOptions options)
    {
        // (The scenario's own weather picked by name (Rough on D3a) is no change: still judged.)
        if (WeatherOf(options.Weather) is BattleWeather weather && !SameWeather(weather, plan.Weather))
        {
            plan.Weather = weather;
            test.Changes.Add($"weather {Words(options.Weather)}");
        }
        if (options.Emcon == TestEmcon.Scenario)
            return;
        string player = plan.Engagement.PlayerSideId;
        foreach (BattleUnit ship in plan.Units.Where(u => u.SideId == player && u.Kind == BattleUnitKind.Ship))
            ship.Silent = options.Emcon == TestEmcon.Silent;
        test.HoldSilent = options.Emcon == TestEmcon.Silent;
        test.Changes.Add($"EMCON {Words(options.Emcon)}");
    }

    private static bool SameWeather(BattleWeather a, BattleWeather b) =>
        b != null && a.SeaState == b.SeaState && a.WindFrom == b.WindFrom && a.WindKnots == b.WindKnots && a.Clouds == b.Clouds
        && a.Rain == b.Rain && a.Snow == b.Snow && a.Fog == b.Fog && a.Thunderstorm == b.Thunderstorm && a.Typhoon == b.Typhoon;

    // Your group: the player's first group of ships, submarines or units ashore (else his first unit); its leader's place.
    private static BattleUnit YourLeader(BattlePlan plan)
    {
        string player = plan.Engagement.PlayerSideId;
        return plan.Units.FirstOrDefault(u => u.SideId == player && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine || u.Kind == BattleUnitKind.Land))
               ?? plan.Units.FirstOrDefault(u => u.SideId == player && u.Kind != BattleUnitKind.Field);
    }

    private static IEnumerable<IGrouping<(int, string), BattleUnit>> EnemyGroups(BattlePlan plan) =>
        plan.Units.Where(u => u.SideId != plan.Engagement.PlayerSideId).GroupBy(u => (u.GroupId, u.GroupName));

    // The nearest enemy group's distance from your group (its nearest unit, an airfield aside); null without places.
    public static double? NearestEnemyNm(BattlePlan plan)
    {
        BattleUnit leader = YourLeader(plan);
        if (leader == null)
            return null;
        List<double> nm = plan.Units.Where(u => u.SideId != plan.Engagement.PlayerSideId && u.Kind != BattleUnitKind.Field)
            .Select(u => GeoPoint.DistanceNm(leader.Position, u.Position)).ToList();
        return nm.Count == 0 ? (double?)null : nm.Min();
    }

    // Every enemy group (its airfields too) moved along the bearing from your group to it by the same amount, so that the nearest is `nm`
    // from your group (none nearer than NearestNm); its aircraft's home fields with them.
    public static void MoveEnemy(BattlePlan plan, double nm)
    {
        BattleUnit leader = YourLeader(plan);
        if (!(NearestEnemyNm(plan) is double nearest) || leader == null)
            return;
        double by = nm - nearest;
        foreach (var group in EnemyGroups(plan).ToList())
        {
            List<BattleUnit> units = group.ToList();
            BattleUnit near = units.OrderBy(u => GeoPoint.DistanceNm(leader.Position, u.Position)).First();
            double at = GeoPoint.DistanceNm(leader.Position, near.Position);
            double move = Math.Max(by, NearestNm - at);
            double bearing = at < 1e-6 ? 90 : GeoPoint.BearingDeg(leader.Position, near.Position);
            GeoPoint Moved(GeoPoint p) => move >= 0 ? GeoPoint.Offset(p, bearing, move) : GeoPoint.Offset(p, bearing + 180, -move);
            foreach (BattleUnit unit in units)
            {
                unit.Position = Moved(unit.Position);
                if (unit.HomeField is GeoPoint home)
                    unit.HomeField = Moved(home);
            }
        }
    }
}

// One line of the statistics screen: a metric's label, value, approved range, status and why.
internal enum StatMark
{
    Pass,
    Fail,
    Pending,
    NotJudged,
}

internal sealed class StatLine
{
    public string Label, Value, Range, Status, Note;
    public StatMark Mark;
}

internal sealed class SideStats
{
    public string SideId, Heading;
    public bool Ours;
    public readonly List<string> Lines = new List<string>();
}

// The statistics screen's content once the runs are done.
internal sealed class TestStats
{
    public string Title, SetUp, Banner, Summary;
    public bool Judged;
    public int Runs;
    public double Ms;
    public readonly List<StatLine> Metrics = new List<StatLine>();
    public readonly List<SideStats> Sides = new List<SideStats>();
}

// A side's losses over the runs: by class, ships, aircraft (a ship's air group's too), value (as the odds count it: AutoResolve.EstimateWork).
internal sealed class SideTally
{
    private readonly BattlePlan _plan;
    private readonly IUnitCatalog _catalog;
    public readonly string SideId;
    private readonly List<BattleUnit> _units;
    private readonly Dictionary<string, double> _values;
    private readonly double _force;
    private readonly Dictionary<string, int> _lostByClass = new Dictionary<string, int>();
    private int _runs, _anyShipLost;
    private double _ships, _aircraft, _land, _value;

    public SideTally(BattlePlan plan, IUnitCatalog catalog, string sideId)
    {
        _plan = plan;
        _catalog = catalog;
        SideId = sideId;
        _units = plan.Units.Where(u => u.SideId == sideId && BattleExit.Fights(u)).ToList();
        _values = _units.ToDictionary(u => u.Tag, u => AutoResolve.RatingOf(catalog, u).Value);
        _force = _units.Sum(u => _values[u.Tag] + AutoResolve.WingValue(catalog, u));
    }

    private static bool Afloat(BattleUnit u) => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine;

    private string ClassOf(BattleUnit u) => _catalog.DisplayName(u.UnitIni);

    public void Add(AutoResolve.Outcome outcome)
    {
        _runs++;
        double value = 0;
        int ships = 0;
        foreach (BattleUnit unit in _units)
        {
            if (outcome.Destroyed.Contains(unit.Tag))
            {
                string name = ClassOf(unit);
                _lostByClass[name] = (_lostByClass.TryGetValue(name, out int n) ? n : 0) + 1;
                value += _values[unit.Tag];
                if (Afloat(unit))
                    ships++;
                else if (unit.Kind == BattleUnitKind.Aircraft)
                    _aircraft++;
                else
                    _land++;
            }
            else if (outcome.Damage.TryGetValue(unit.Tag, out double damage))
                value += _values[unit.Tag] * Math.Max(0, damage - (unit.Hull?.Damage ?? 0));
        }
        foreach (var (sideId, _, unitIni) in outcome.AirWingLost)
            if (sideId == SideId)
            {
                _aircraft++;
                value += Scoring.AircraftValue(_catalog.Aircraft(unitIni));
            }
        _ships += ships;
        if (ships > 0)
            _anyShipLost++;
        _value += value;
    }

    public SideStats Stats(string heading, bool ours)
    {
        var stats = new SideStats { SideId = SideId, Heading = heading, Ours = ours };
        int runs = Math.Max(1, _runs);
        string Mean(double sum) => (sum / runs).ToString("0.00", CultureInfo.InvariantCulture);
        string Rate(double share) => $"{100 * share:0.#} %";
        int afloat = _units.Count(Afloat), aircraft = _units.Count(u => u.Kind == BattleUnitKind.Aircraft), ashore = _units.Count(u => u.Kind == BattleUnitKind.Land);
        if (afloat > 0)
            stats.Lines.Add($"Ships lost a run: {Mean(_ships)} of {afloat} (at least one lost in {Rate(_anyShipLost / (double)runs)} of the runs)");
        bool groups = _units.Any(u => AutoResolve.WingValue(_catalog, u) > 0);
        if (aircraft > 0 || groups)
            stats.Lines.Add($"Aircraft lost a run: {Mean(_aircraft)}{(aircraft > 0 ? $" of {aircraft} in the plan" : "")}{(groups ? " (the ships' air groups' counted too)" : "")}");
        if (ashore > 0)
            stats.Lines.Add($"Units ashore lost a run: {Mean(_land)} of {ashore}");
        stats.Lines.Add($"Value lost a run: {Rate(_force > 0 ? _value / runs / _force : 0)} of the force (damage counted by its share)");
        foreach (var g in _units.GroupBy(ClassOf).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
            stats.Lines.Add($"{g.Key} × {g.Count()}: lost {Rate((_lostByClass.TryGetValue(g.Key, out int n) ? n : 0) / (double)(g.Count() * runs))}");
        return stats;
    }
}

// (0.26, auto-resolve test menu: 1,000 runs on seeds 0-999 like the scoreboard, spread over frames (~8 ms a
// frame) with a "Running N/1000" line and Cancel) The runs of a prepared test, a few each Step, in seed order: each run tallied at once
// (MetricTally, SideTally) and dropped, so memory stays flat; a benchmark with a mean in points then fights its swapped plan on the same
// seeds ("after the swap"). Done: the statistics (Stats); a run that throws ends the work (Failed) with nothing to show.
internal sealed class TestRunWork
{
    public const double FrameBudgetMs = 8;

    public readonly PreparedTest Test;
    public readonly int Runs;
    private readonly List<MetricTally> _metrics = new List<MetricTally>(), _swapped = new List<MetricTally>();
    private readonly SideTally[] _sides;
    private int _done;

    public TestRunWork(PreparedTest test, int runs = BenchmarkScoring.Runs)
    {
        Test = test;
        Runs = runs;
        if (test.Entry.Kind == TestKind.Benchmark)
        {
            _metrics.AddRange(test.Entry.Case.Metrics.Select(m => new MetricTally(m)));
            if (test.Swapped != null)
                _swapped.AddRange(test.Entry.Case.Metrics.Where(m => m.Measured && m.InPoints).Select(m => new MetricTally(m)));
        }
        _sides = new[] { test.Plan.Engagement.PlayerSideId, test.Plan.Engagement.EnemySideId }.Select(s => new SideTally(test.Plan, test.Catalog, s)).ToArray();
        Total = runs * (_swapped.Count > 0 ? 2 : 1);
    }

    public int Total { get; }
    public int Done => _done;
    public bool Finished { get; private set; }
    public bool Cancelled { get; private set; }
    public Exception Failed { get; private set; }
    public double Ms { get; private set; }
    public TestStats Stats { get; private set; }
    // A benchmark's metrics as measured, in the scoreboard's order (its "after the swap" lines after theirs): TestMenuTests compares them.
    public readonly List<MetricResult> Results = new List<MetricResult>();

    public string Progress => Finished ? "" : _done < Runs ? $"Running {_done}/{Runs}" : $"Running {_done}/{Total} (the sides swapped, for the swap's line)";

    public void Cancel()
    {
        Cancelled = true;
        Finished = true;
    }

    // Runs for about `budgetMs` (at least one) while not finished; true once finished.
    public bool Step(double budgetMs = FrameBudgetMs)
    {
        if (Finished)
            return true;
        Stopwatch watch = Stopwatch.StartNew();
        try
        {
            do
                RunOne();
            while (!Finished && watch.Elapsed.TotalMilliseconds < budgetMs);
            Ms += watch.Elapsed.TotalMilliseconds;
            // (The statistics made inside the guard too: a failure there is Failed, not a silent "Cancelled".)
            if (Finished && !Cancelled)
                Stats = MakeStats();
        }
        catch (Exception e)
        {
            Failed = e;
            Finished = true;
            Stats = null;
        }
        return Finished;
    }

    // All at once (the tests).
    public TestRunWork RunAll()
    {
        while (!Step(double.PositiveInfinity))
        {
        }
        return this;
    }

    private void RunOne()
    {
        bool swapped = _done >= Runs;
        int seed = swapped ? _done - Runs : _done;
        BattlePlan plan = swapped ? Test.Swapped : Test.Plan;
        AutoResolve.Outcome outcome = Test.Resolve(plan, seed);
        var run = new BenchRun { Plan = plan, Outcome = outcome, Catalog = Test.Catalog, Seed = seed };
        foreach (MetricTally tally in swapped ? _swapped : _metrics)
            tally.Add(run);
        if (!swapped)
            foreach (SideTally side in _sides)
                side.Add(outcome);
        _done++;
        Finished = _done >= Total;
    }

    private TestStats MakeStats()
    {
        PreparedTest test = Test;
        var stats = new TestStats { Title = test.Title, Judged = test.Judged, Runs = Runs, Ms = Ms };
        string player = test.Plan.Engagement.PlayerSideId;
        stats.SetUp = $"{Runs:N0} runs (seeds 0-{Runs - 1}) · you command {test.SideName(player)}"
                      + (test.Changes.Count > 0 ? $" · {string.Join(" · ", test.Changes)}" : " · the scenario's own set-up");
        if (test.Entry.Kind == TestKind.Benchmark)
        {
            List<MetricResult> results = Results;
            foreach (MetricTally tally in _metrics)
            {
                results.Add(tally.Result());
                if (_swapped.FirstOrDefault(s => s.Metric == tally.Metric) is MetricTally swap)
                {
                    MetricResult after = swap.Result();
                    after.Swapped = true;
                    results.Add(after);
                }
            }
            foreach (MetricResult m in results)
                stats.Metrics.Add(Line(m, test.Judged));
            if (!test.Judged)
                stats.Banner = $"Set-up changed ({string.Join("; ", test.Changes)}): ranges for reference";
            int Count(string status) => results.Count(m => m.Status.StartsWith(status, StringComparison.Ordinal));
            stats.Summary = test.Judged
                ? $"{Count("PASS")} PASS · {Count("FAIL")} FAIL · {Count("PENDING")} PENDING · {Count("N/A")} N/A"
                : $"{stats.Metrics.Count(l => l.Mark == StatMark.Pass)} in range · {stats.Metrics.Count(l => l.Mark == StatMark.Fail || l.Mark == StatMark.Pending)} out of range · {Count("N/A")} N/A";
        }
        else
            stats.Summary = test.Entry.Kind == TestKind.BigBattle ? "No approved ranges: the figures only." : "An AI dev battle: no approved ranges, the figures only.";
        foreach (SideTally side in _sides)
            stats.Sides.Add(side.Stats(side.SideId == player ? $"{test.SideName(side.SideId)}, yours" : test.SideName(side.SideId), side.SideId == player));
        return stats;
    }

    // A metric's line: judged, the scoreboard's status; with the set-up changed, in or out of its range (the same colours).
    internal static StatLine Line(MetricResult m, bool judged)
    {
        string why = m.Metric.Measured ? m.Metric.Note : m.Metric.Why;
        if (m.Metric.Pending != null)
            why = (why != null ? why + "; " : "") + "pending: " + m.Metric.Pending;
        var line = new StatLine { Label = m.Label, Value = BenchmarkScoring.ValueText(m), Range = m.Metric.Range, Note = why ?? "" };
        bool na = m.Status.StartsWith("N/A", StringComparison.Ordinal);
        line.Mark = na ? StatMark.NotJudged : m.Status == "PASS" ? StatMark.Pass : m.Status == "PENDING" ? StatMark.Pending : StatMark.Fail;
        line.Status = judged || na ? m.Status : m.Status == "PASS" ? "in range" : m.Status == "PENDING" ? "out of range (pending)" : "out of range";
        return line;
    }
}
