using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve step 2) The benchmark scoreboard: `dotnet run --project tests/Core.Tests -- --benchmarks [id ...]` (TestRunner hands
// "--benchmarks" here; the normal run never comes here). Each case of the approved list (Benchmarks.All) is resolved Runs times, seeds 0 to
// Runs-1, through today's AutoResolve.Resolve, and each metric is printed with its measured value, its approved range and PASS, FAIL or
// "N/A until step N"; then the invariants (docs/AUTO-RESOLVE-BENCHMARKS.md I1-I8) over the same runs, and the time a resolution takes (the
// plan's target: a typical battle under 2 ms). Never a failure of the suite: it always exits 0 unless the harness itself breaks (a unit
// missing from the snapshot, a loadout a type hasn't). A full run (no ids) also writes ScoreboardFile, kept in git: each build step's
// commit shows how it moved the scoreboard (the timings move with the machine; everything else is seeded and repeats exactly).
//
// The invariants as far as today's Outcome can show them (not which band or salvo did what; (0.26, step 3) what destroyed units fired is
// in it since D5 was fixed):
// - I1 (partial): a weapon fired that reaches none of the bands fought, or whose minimum is beyond the farthest (ships', submarines' and
//   batteries' weapons other than anti-air ones, which meet raiders and missiles over the ship; aircraft's air-to-air missiles; strikes
//   and anti-submarine drops are released at the target). An ASROC fired in a battle over at 12 nm is caught, one fired in a battle that
//   went on to 3 nm can't be told from one fired there: the event log (step 4) makes it whole.
// - I2: rounds fired of each weapon at most what the unit carried (its hull's, its class's loadout, its aircraft's loadout; a unit ashore
//   its file's): the engine's "ground-*" weapons, made from a battery's rating, are rounds it doesn't carry.
// - I3 (partial, a count): the enemy units hit at most the rounds a side fired, on runs where all the side fired is known (no air group
//   aloft: their fire isn't in Outcome.Fired; step 2 also needed none of it lost, D5).
// - I5 (partial): every weapon fired (anti-air aside) has something in the battle it may attack (TargetType, an installation-only weapon
//   not at a mobile unit ashore: BenchCase.Mobile); and, where all the side fired is known, every enemy unit it hit was one some weapon it
//   fired may attack.
// - I6: the case fought again with PlayerSideId swapped and the units listed in reverse: no rate metric (nor mean in points: N4) moves more than 3
//   points, shown with the shift's standard error; a mean in points is also shown measured after the swap, against its range.
// - I7: every seed fought again on a plan built anew gives the same outcome (destroyed, damage, fired, hours, air wing losses) and (0.26,
//   auto-resolve step 4) the same event log, field by field (ExchangeLog.Canonical): "same result and same report".
// - I8 (0.26, auto-resolve step 4): every run's event log adds up to its outcome (ExchangeLog.Check: each loss with its line and what
//   caused it, each point of damage, each wing aircraft lost, each round fired).
// - I4 (0.26, auto-resolve step 5): every round that hit a unit was fired by a side holding a contact on it in that band (ExchangeLog.
//   CheckDetection, from the log's Detected and ContactLost events); the datum exception is never taken (a datum raises the chance, +10).
//
// ((0.26, auto-resolve test menu) The benchmark definitions (Benchmark.cs and the lists) and the scoring the in-game test menu shares with
// the scoreboard (BenchmarkScoring: Resolve, Measure, MetricResult, MetricTally) live in src/Core/Sim/Benchmarks since then; this file
// keeps what only the scoreboard does: the invariants, its text and its file.)
internal static class BenchmarkRunner
{
    public const int Runs = BenchmarkScoring.Runs;
    public const double SwapTolerance = 3;
    // ((0.26, auto-resolve step 8) I6 passes when the shift is at most max(3 points, 3 standard errors of the shift):
    // 1,000 seeds each way give a rate near 50 % a standard error of about 2.2 points on the shift, so a flat 3 failed on noise alone.)
    public const double SwapErrors = 3;
    public const string I6Name = "swapping the player's side moves no rate > max(3 points, 3 standard errors)";

    public static double SwapAllowed(double error) => Math.Max(SwapTolerance, SwapErrors * error);
    // A fire metric measured on some runs only (BenchMetric.When) is judged on this many runs at least. (Step 2's fire
    // metrics counted the runs their shooters survived, "N/A until step 3" under it; since step 3, D5, they count every run.)
    public const int MinSample = BenchmarkScoring.MinSample;
    public static string ScoreboardFile => Path.Combine(Path.GetDirectoryName(TestPaths.Fixture), "..", "benchmarks-scoreboard.txt");

    public static int Run(IEnumerable<string> ids)
    {
        List<string> wanted = ids.Where(i => !string.IsNullOrWhiteSpace(i)).ToList();
        bool Wanted(string id) => wanted.Count == 0 || wanted.Any(w => id.Equals(w, StringComparison.OrdinalIgnoreCase));
        List<Benchmark> all = Benchmarks.All();
        var cases = all.SelectMany(b => b.Cases.Where(c => Wanted(b.Id) || Wanted(c.Id)).Select(c => (Bench: b, Case: c))).ToList();
        if (cases.Count == 0)
        {
            Console.WriteLine($"No benchmark {string.Join(", ", wanted)}: {string.Join(" ", all.Select(b => b.Id))}");
            return 1;
        }
        var catalogs = new Dictionary<int, SnapshotCatalog>();
        var results = new List<CaseResult>();
        var clock = Stopwatch.StartNew();
        foreach (var (bench, c) in cases)
        {
            if (!catalogs.TryGetValue(c.Year, out SnapshotCatalog catalog))
                catalogs[c.Year] = catalog = SnapshotCatalog.Load(c.Year);
            results.Add(Score(bench, c, catalog));
            Console.Error.Write($"\r  {results.Count}/{cases.Count} cases ({c.Id})      ");
        }
        Console.Error.WriteLine($"\r  {cases.Count} cases scored in {clock.Elapsed.TotalSeconds:0} s            ");
        Console.Write(Scoreboard(results, all.Count, catalogs.Values.First().Data));
        if (wanted.Count == 0)
        {
            // The file without each case's timing, which moves on every run: its diff shows only what changed.
            File.WriteAllText(ScoreboardFile, Scoreboard(results, all.Count, catalogs.Values.First().Data, caseTimings: false).Replace("\r\n", "\n"));
            Console.WriteLine($"Written to {Path.GetFullPath(ScoreboardFile)}");
        }
        return 0;
    }

    public sealed class CaseResult
    {
        public Benchmark Bench;
        public BenchCase Case;
        public readonly List<MetricResult> Metrics = new List<MetricResult>();
        public readonly List<(string Id, string Name, string Status, string Detail)> Invariants = new List<(string, string, string, string)>();
        public double MeanMs, MaxMs;
        public int Runs;
    }

    // One case: its runs, its metrics, its invariants.
    public static CaseResult Score(Benchmark bench, BenchCase c, IUnitCatalog catalog, int runs = Runs)
    {
        var result = new CaseResult { Bench = bench, Case = c, Runs = runs };
        BattlePlan plan = c.Build(catalog);
        // (Warmed up once, untimed: the first call JIT-compiles the engine.)
        Resolve(plan, catalog, c, -1);
        var timer = new Stopwatch();
        var main = new List<BenchRun>(runs);
        for (int seed = 0; seed < runs; seed++)
        {
            timer.Restart();
            AutoResolve.Outcome outcome = Resolve(plan, catalog, c, seed);
            timer.Stop();
            double ms = timer.Elapsed.TotalMilliseconds;
            result.MeanMs += ms / runs;
            result.MaxMs = Math.Max(result.MaxMs, ms);
            main.Add(new BenchRun { Plan = plan, Outcome = outcome, Catalog = catalog, Seed = seed });
        }
        foreach (BenchMetric metric in c.Metrics)
            result.Metrics.Add(Measure(metric, main));
        if (Environment.GetEnvironmentVariable("DCM_FATES") == "1")
            Fates(c, main);

        // I7: the same seeds on a plan built anew.
        BattlePlan again = c.Build(catalog);
        int differ = 0;
        string firstDiffer = null;
        for (int seed = 0; seed < runs; seed++)
            if (Print(Resolve(again, catalog, c, seed)) != Print(main[seed].Outcome))
            {
                differ++;
                firstDiffer ??= $"seed {seed}";
            }

        // I6: the player's side swapped, the units listed the other way round.
        BattlePlan swapped = c.Build(catalog);
        swapped.Engagement.PlayerSideId = plan.Engagement.EnemySideId;
        swapped.Engagement.EnemySideId = plan.Engagement.PlayerSideId;
        swapped.Units.Reverse();
        var mirror = Enumerable.Range(0, runs).Select(seed => new BenchRun { Plan = swapped, Outcome = Resolve(swapped, catalog, c, seed), Catalog = catalog, Seed = seed }).ToList();
        // Rates and means in points both (N4's blue - red loss rate), each with the standard error of the shift.
        // ((0.26, step 8) A mean in points (N4's blue - red) is judged on its own range only, measured both ways below:
        // the swap negates it, so its shift would count the difference twice.)
        var shifts = c.Metrics.Where(m => m.Measured && m.Percent)
            .Select(m => (Metric: m, Shift: Math.Abs((Measure(m, mirror).Value ?? 0) - (Measure(m, main).Value ?? 0)),
                          Error: Math.Sqrt(Math.Pow(StandardError(m, main), 2) + Math.Pow(StandardError(m, mirror), 2))))
            .OrderByDescending(s => s.Shift / SwapAllowed(s.Error)).ToList();
        foreach (BenchMetric metric in c.Metrics.Where(m => m.Measured && m.InPoints))
        {
            MetricResult after = Measure(metric, mirror);
            after.Swapped = true;
            result.Metrics.Insert(result.Metrics.FindIndex(m => m.Metric == metric) + 1, after);
        }

        result.Invariants.Add(Check("I1", "no weapon fired outside its range (partial)", main, r => RangeBreach(r, c)));
        result.Invariants.Add(Check("I2", "rounds fired <= rounds aboard", main, Overdrawn));
        result.Invariants.Add(Check("I3", "units hit <= rounds fired (partial, a count)", main, r => Overhit(r, c), r => Known(r, c, r.Plan.Engagement.PlayerSideId) || Known(r, c, r.Plan.Engagement.EnemySideId)));
        result.Invariants.Add(Check("I4", "nothing fired at an undetected unit", main, r => r.Outcome.Log == null ? "no event log" : r.Outcome.Log.CheckDetection()));
        result.Invariants.Add(Check("I5", "weapons only at targets they can attack (partial)", main, r => WrongTarget(r, c)));
        result.Invariants.Add(shifts.Count == 0
            ? ("I6", I6Name, "N/A", "no rate metric measured today")
            : ("I6", I6Name, shifts[0].Shift <= SwapAllowed(shifts[0].Error) + 1e-9 ? "PASS" : "FAIL",
               $"largest shift {shifts[0].Shift:0.#} points (standard error {shifts[0].Error:0.#}, allowed {SwapAllowed(shifts[0].Error):0.#}: {shifts[0].Metric.Name})"));
        result.Invariants.Add(("I7", "same seed, same result and log", differ == 0 ? "PASS" : "FAIL", differ == 0 ? $"{runs} seeds repeated" : $"{differ} of {runs} seeds differ, first {firstDiffer}"));
        // ((0.26, auto-resolve step 4) The event log of every run accounts for its outcome: ExchangeLog.Check.)
        result.Invariants.Add(Check("I8", "the salvo report adds up to the outcome", main, r => r.Outcome.Log == null ? "no event log" : r.Outcome.Log.Check(r.Outcome)));
        return result;
    }

    // (Tuning, step 8) DCM_FATES=1: what became of each attack weapon's rounds over the runs, per weapon (fired, then each fate: what stopped
    // them), on stderr. A diagnostic only.
    private static void Fates(BenchCase c, List<BenchRun> runs)
    {
        var fired = new Dictionary<string, int>();
        var fates = new Dictionary<string, Dictionary<string, int>>();
        foreach (BenchRun r in runs)
        {
            if (r.Outcome.Log == null)
                continue;
            foreach (LogSalvo s in r.Outcome.Log.Salvos)
            {
                if (s.Phase == LogPhase.MissileDefence || s.Phase == LogPhase.AirDefence)
                    continue;
                string key = $"{s.Phase}:{s.Weapon}";
                fired[key] = (fired.TryGetValue(key, out int f) ? f : 0) + s.Rounds;
                if (!fates.TryGetValue(key, out var d))
                    fates[key] = d = new Dictionary<string, int>();
                foreach (LogRound round in s.Results)
                {
                    string fate = round.Fate == RoundFate.ShotDown ? $"SAM {round.ByWeapon}" : round.Fate == RoundFate.Decoyed ? $"decoy {round.ByWeapon}" : round.Fate.ToString();
                    d[fate] = (d.TryGetValue(fate, out int n) ? n : 0) + round.Count;
                }
            }
        }
        Console.Error.WriteLine($"\n[fates {c.Id}] per run:");
        foreach (var kv in fired.OrderByDescending(k => k.Value))
            Console.Error.WriteLine($"  {kv.Key,-40} fired {kv.Value / (double)runs.Count,6:0.00}  " +
                                    string.Join(", ", fates[kv.Key].OrderByDescending(x => x.Value).Select(x => $"{x.Key} {x.Value / (double)runs.Count:0.00}")));
    }

    // ((0.26, step 6) A plan with places fights from its real separation, band 0: BenchCase.StartAt; (0.26, test menu) shared with the menu.)
    private static AutoResolve.Outcome Resolve(BattlePlan plan, IUnitCatalog catalog, BenchCase c, int seed) => BenchmarkScoring.Resolve(plan, catalog, c, seed);

    // The standard error of a metric's value over the runs (in its unit: points for a rate), 0 with fewer than two.
    private static double StandardError(BenchMetric metric, List<BenchRun> runs)
    {
        List<double> values = (metric.When == null ? runs : runs.Where(metric.When)).Select(r => metric.Value(r) * (metric.Percent ? 100 : 1)).ToList();
        if (values.Count < 2)
            return 0;
        double mean = values.Average();
        return Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / (values.Count - 1) / values.Count);
    }

    // ((0.26, auto-resolve test menu) Shared with the in-game menu: BenchmarkScoring.Measure, run by run through MetricTally.)
    public static MetricResult Measure(BenchMetric metric, List<BenchRun> runs) => BenchmarkScoring.Measure(metric, runs);

    // An invariant over the runs (`applies`: the runs it can be checked on): PASS with no breach, else FAIL with the runs that broke it and
    // the first breach.
    private static (string, string, string, string) Check(string id, string name, List<BenchRun> runs, Func<BenchRun, string> breach, Func<BenchRun, bool> applies = null)
    {
        List<BenchRun> checkable = applies == null ? runs : runs.Where(applies).ToList();
        if (checkable.Count == 0)
            return (id, name, "N/A", "no run where today's Outcome shows it");
        var breaches = checkable.Select(breach).Where(b => b != null).ToList();
        string on = checkable.Count == runs.Count ? $"{runs.Count} runs" : $"{checkable.Count} of {runs.Count} runs checkable";
        return breaches.Count == 0 ? (id, name, "PASS", on) : (id, name, "FAIL", $"{breaches.Count} of {on}: {breaches[0]}");
    }

    // I1 (partial): see the class comment.
    private static string RangeBreach(BenchRun run, BenchCase c)
    {
        // ((0.26, step 6) The bands fought, from the log: a real start's, an opening band's.)
        List<double> fought = run.Outcome.Log.Bands.Select(ExchangeLog.NmOf).Where(nm => !double.IsNaN(nm)).ToList();
        if (fought.Count == 0)
            return null;
        double far = fought.Max(), near = fought.Min();
        foreach (BattleUnit unit in run.Plan.Units)
            if (run.Outcome.Fired.TryGetValue(unit.Tag, out var fired))
                foreach (var (ammo, rounds) in fired)
                {
                    WeaponSpec w = BenchSpec.Of(run.Catalog, ammo);
                    bool aircraft = unit.Kind == BattleUnitKind.Aircraft;
                    if (rounds <= 0 || (aircraft ? !(w.Aaw && w.Missile) : w.Aaw))
                        continue;
                    // ((0.26, step 8: CAP fighters engage raiders once the raiders are within their air-to-air missile reach of
                    // that station, in any band) A fighter of a side with ships, against a raid: the reach its CAP station needs
                    // (WeaponExchange.CapReachNm: its doctrine's CapNm, the raid's longest release, the band), the nearest over the bands.)
                    double needed = near;
                    if (aircraft && run.Plan.Units.Any(u => u.SideId == unit.SideId && u.Kind == BattleUnitKind.Ship))
                    {
                        double release = run.Plan.Units.Where(u => u.SideId != unit.SideId && u.Kind == BattleUnitKind.Aircraft)
                            .SelectMany(u => run.Catalog.Aircraft(u.UnitIni).Loadout(u.LoadoutName).Weapons.Keys).Select(k => BenchSpec.Of(run.Catalog, k))
                            .Where(s => s.PrimaryAsuw && (s.Asuw || s.Land)).Select(WeaponExchange.ReleaseNm).DefaultIfEmpty(-1).Max();
                        // ((0.26, auto-resolve 10c) The raid's way in from where it started, as the engine has it (WeaponExchange.RaidFromNm):
                        // the farthest raider's start from the side's nearest ship, the band's range when that is farther; a raider an
                        // aircraft whose loadout has a strike weapon, as `release` takes them (not a fighter escort).)
                        List<BattleUnit> ships = run.Plan.Units.Where(u => u.SideId == unit.SideId && u.Kind == BattleUnitKind.Ship).ToList();
                        double from = run.Plan.Units.Where(u => u.SideId != unit.SideId && u.Kind == BattleUnitKind.Aircraft
                                                                && run.Catalog.Aircraft(u.UnitIni).Loadout(u.LoadoutName).Weapons.Keys.Select(k => BenchSpec.Of(run.Catalog, k))
                                                                    .Any(s => s.PrimaryAsuw && (s.Asuw || s.Land)))
                            .Select(u => ships.Min(s => DynamicCampaignMod.Core.Geo.GeoPoint.DistanceNm(u.Position, s.Position))).DefaultIfEmpty(0).Max();
                        if (release >= 0)
                            needed = Math.Min(near, fought.Min(nm => WeaponExchange.CapReachNm(DynamicCampaignMod.Core.BattleAI.Doctrine.Of(unit.Nation).CapNm, release, Math.Max(nm, from))));
                    }
                    if (w.RangeNm + 1e-6 < needed)
                        return $"{unit.UnitIni} fired {ammo} ({w.RangeNm:0.#} nm), nearest band fought {near:0} nm";
                    if (w.MinRangeNm > far + 1e-6)
                        return $"{unit.UnitIni} fired {ammo} (minimum {w.MinRangeNm:0.#} nm), farthest band fought {far:0} nm";
                }
        return null;
    }

    // What a unit carried into the battle: its hull's rounds, its class's loadout, its aircraft's loadout; a unit ashore its file's.
    private static IReadOnlyDictionary<string, int> Carried(BattleUnit unit, IUnitCatalog catalog) => unit.Kind switch
    {
        BattleUnitKind.Aircraft => catalog.Aircraft(unit.UnitIni).Loadout(unit.LoadoutName).Weapons,
        _ when unit.Hull != null => unit.Hull.Ammo,
        _ => catalog.Ship(unit.UnitIni).AmmoFor(null),
    };

    // I2.
    private static string Overdrawn(BenchRun run)
    {
        foreach (BattleUnit unit in run.Plan.Units)
            if (run.Outcome.Fired.TryGetValue(unit.Tag, out var fired))
            {
                IReadOnlyDictionary<string, int> carried = Carried(unit, run.Catalog);
                foreach (var (ammo, rounds) in fired)
                {
                    int aboard = carried.TryGetValue(ammo, out int n) ? n : 0;
                    if (rounds > aboard)
                        return $"{unit.UnitIni} fired {rounds} {ammo}, carried {aboard}";
                }
            }
        return null;
    }

    // All a side fired is in Outcome.Fired: (step 2: none of its units lost; (0.26, step 3) D5 fixed, the lost's fire is in it) no air group
    // of its ships aloft (their aircraft aren't units): none of its ships carries an aircraft with a loadout for what the enemy has here
    // (WeaponExchange.AirWingLoadout, as AirWing picks it; a frigate's SH-2F has none against ships).
    private static bool Known(BenchRun run, BenchCase c, string side)
    {
        if (!c.Launch)
            return true;
        List<BattleUnit> enemy = run.Plan.Units.Where(u => u.SideId != side).ToList();
        bool air = enemy.Any(u => u.Kind == BattleUnitKind.Aircraft), subs = enemy.Any(u => u.Kind != BattleUnitKind.Aircraft && u.Kind != BattleUnitKind.Land && run.Catalog.IsSubmarine(u.UnitIni));
        bool ships = enemy.Any(u => u.Kind == BattleUnitKind.Ship && !run.Catalog.IsSubmarine(u.UnitIni)), land = enemy.Any(u => u.Kind == BattleUnitKind.Land);
        return !run.Of(side).Where(u => u.Kind == BattleUnitKind.Ship).SelectMany(u => run.Catalog.Ship(u.UnitIni).AirGroupOf(u.Variant))
            .Any(g => g.Count > 0 && WeaponExchange.AirWingLoadout(run.Catalog.Aircraft(g.Aircraft), air, ships, subs, land, run.Catalog) != null);
    }

    private static IEnumerable<string> Sides(BenchRun run) => new[] { run.Plan.Engagement.PlayerSideId, run.Plan.Engagement.EnemySideId };

    // I3 (partial).
    private static string Overhit(BenchRun run, BenchCase c)
    {
        foreach (string side in Sides(run).Where(s => Known(run, c, s)))
        {
            int hit = run.Plan.Units.Count(u => u.SideId != side && u.Kind != BattleUnitKind.Field && run.Hit(u));
            int fired = run.Fired(side);
            if (hit > fired)
                return $"{side}: {hit} enemy units hit with {fired} rounds fired";
        }
        return null;
    }

    // Whether a weapon may be fired at this unit (I5): its target types, an installation-only weapon not at a mobile unit ashore.
    private static bool MayAttack(WeaponSpec w, BattleUnit target, IUnitCatalog catalog) => target.Kind switch
    {
        BattleUnitKind.Aircraft => w.Aaw,
        BattleUnitKind.Land => w.Land && !(BenchCase.InstallationOnly.Contains(w.Key) && BenchCase.Mobile.Contains(target.UnitIni)),
        BattleUnitKind.Field => false,
        _ when catalog.IsSubmarine(target.UnitIni) => w.Asw,
        _ => w.Asuw,
    };

    // I5 (partial).
    private static string WrongTarget(BenchRun run, BenchCase c)
    {
        foreach (string side in Sides(run))
        {
            List<BattleUnit> enemy = run.Plan.Units.Where(u => u.SideId != side && u.Kind != BattleUnitKind.Field).ToList();
            var fired = run.Of(side).Where(u => run.Outcome.Fired.ContainsKey(u.Tag))
                .SelectMany(u => run.Outcome.Fired[u.Tag].Where(f => f.Value > 0).Select(f => (Unit: u, Weapon: BenchSpec.Of(run.Catalog, f.Key)))).ToList();
            foreach (var (unit, w) in fired.Where(f => !f.Weapon.Aaw))
                if (!enemy.Any(t => MayAttack(w, t, run.Catalog)))
                    return $"{unit.UnitIni} fired {w.Key}, which can attack nothing of the enemy's here";
            if (!Known(run, c, side))
                continue;
            foreach (BattleUnit target in enemy.Where(run.Hit))
                if (!fired.Any(f => MayAttack(f.Weapon, target, run.Catalog)))
                    return $"{target.UnitIni} hit, though {side} fired nothing that may attack it ({string.Join(", ", fired.Select(f => f.Weapon.Key).Distinct())})";
        }
        return null;
    }

    // An outcome in full, for I7.
    private static string Print(AutoResolve.Outcome o)
    {
        var text = new StringBuilder();
        text.Append(o.Hours.ToString("R")).Append('|').Append(o.AircraftLost).Append('|');
        text.Append(string.Join(",", o.Destroyed.OrderBy(t => t, StringComparer.Ordinal))).Append('|');
        text.Append(string.Join(",", o.Damage.OrderBy(d => d.Key, StringComparer.Ordinal).Select(d => $"{d.Key}={d.Value:R}"))).Append('|');
        text.Append(string.Join(",", o.Fired.OrderBy(f => f.Key, StringComparer.Ordinal)
            .Select(f => f.Key + ":" + string.Join("+", f.Value.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value}"))))).Append('|');
        text.Append(string.Join(",", o.AirWingLost.Select(l => $"{l.SideId}/{l.CarrierTag}/{l.UnitIni}").OrderBy(t => t, StringComparer.Ordinal)));
        // ((0.26, auto-resolve step 4) And its event log: the same report.)
        text.Append('|').Append(o.Log?.Canonical());
        return text.ToString();
    }

    private static string Value(MetricResult m) => BenchmarkScoring.ValueText(m);

    public static string Scoreboard(List<CaseResult> results, int benchmarks, UnitSnapshot data, bool caseTimings = true)
    {
        var text = new StringBuilder();
        void Line(string s = "") => text.Append(s).Append('\n');
        var metrics = results.SelectMany(r => r.Metrics).ToList();
        var invariants = results.SelectMany(r => r.Invariants).ToList();
        int Count(IEnumerable<string> statuses, string status) => statuses.Count(s => s.StartsWith(status, StringComparison.Ordinal));

        Line("AUTO-RESOLVE BENCHMARK SCOREBOARD");
        Line($"docs/AUTO-RESOLVE-BENCHMARKS.md: {results.Select(r => r.Bench.Id).Distinct().Count()} of {benchmarks} benchmarks, {results.Count} cases, "
             + $"{results[0].Runs} runs each (seeds 0-{results[0].Runs - 1}), through AutoResolve.Resolve as built; game data {data.Game} (tests/Core.Tests/fixtures/game_units_*.json).");
        Line("(0.26, step 8) Hard tests: every metric but a PENDING one, and every invariant, must pass (BenchmarkHardTests). Run: dotnet run --project tests/Core.Tests -- --benchmarks [id ...]");
        Line();
        Line("SUMMARY");
        Line($"  metrics:    {Count(metrics.Select(m => m.Status), "PASS")} PASS, {Count(metrics.Select(m => m.Status), "FAIL")} FAIL, {Count(metrics.Select(m => m.Status), "PENDING")} PENDING, {Count(metrics.Select(m => m.Status), "N/A")} N/A (of {metrics.Count})");
        Line($"  invariants: {Count(invariants.Select(i => i.Status), "PASS")} PASS, {Count(invariants.Select(i => i.Status), "FAIL")} FAIL, {Count(invariants.Select(i => i.Status), "N/A")} N/A (of {invariants.Count} case checks)");
        foreach (var group in invariants.GroupBy(i => i.Id))
            Line($"    {group.Key} {group.First().Name}: {Count(group.Select(i => i.Status), "PASS")} pass, {Count(group.Select(i => i.Status), "FAIL")} fail, {Count(group.Select(i => i.Status), "N/A")} n/a"
                 + (group.Any(i => i.Status == "FAIL") ? $" ({string.Join(", ", results.Where(r => r.Invariants.Any(i => i.Id == group.Key && i.Status == "FAIL")).Select(r => r.Case.Id))})" : ""));
        CaseResult slowest = results.OrderByDescending(r => r.MeanMs).First();
        Line($"  time a resolution: {results.Average(r => r.MeanMs):0.000} ms mean over the cases, slowest case {slowest.Case.Id} {slowest.MeanMs:0.000} ms (its worst run {slowest.MaxMs:0.0} ms); "
             + $"target a typical battle < 2 ms: {(results.Average(r => r.MeanMs) < 2 ? "met" : "NOT met")}");
        Line();
        Line("WORST OFFENDERS (furthest outside the approved range, in range widths)");
        foreach (var (r, m) in results.SelectMany(r => r.Metrics.Where(m => m.Status == "FAIL").Select(m => (r, m))).OrderByDescending(x => x.m.Miss).Take(12))
            Line($"  {r.Case.Id,-4} {m.Label,-52} {Value(m),10}  approved {m.Metric.Range}");
        Line();
        foreach (CaseResult r in results)
        {
            Line($"== {r.Case.Id}  {r.Bench.Title}  [{r.Case.Year}{(r.Case.Launch ? "" : ", no air group aloft")}]{(caseTimings ? $"  {r.MeanMs:0.000} ms a resolution" : "")}");
            Line($"   {r.Case.Title}");
            foreach (string gap in r.Case.Gaps)
                Line($"   gap: {gap}");
            foreach (MetricResult m in r.Metrics)
            {
                // ((0.26, step 3) D5 fixed: a fire metric counts every run, the lost's fire with the survivors'.)
                string why = m.Metric.Measured ? m.Metric.Note : m.Metric.Why;
                if (m.Metric.Pending != null)
                    why = (why != null ? why + "; " : "") + "pending: " + m.Metric.Pending;
                Line($"   {m.Status,-17} {m.Label,-52} {Value(m),10}  approved {m.Metric.Range}{(why != null ? $"  ({why})" : "")}");
            }
            foreach (var (id, name, status, detail) in r.Invariants)
                Line($"   {status,-17} {id} {name,-49} {detail}");
            Line();
        }
        return text.ToString();
    }
}
