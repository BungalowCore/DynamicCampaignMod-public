using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.26, auto-resolve test menu) Shared by the mod and the tests since the in-game test menu (the auto-resolve
// test menu): moved from tests/Core.Tests/Benchmarks to Core unchanged but for this namespace and BenchCase.BuildAt (a changed start); the
// scoreboard (the tests' BenchmarkRunner) and the menu (BenchmarkScoring, TestMenu) score them through the same code.
namespace DynamicCampaignMod.Core.Sim.Benchmarking;

// (0.26, auto-resolve step 2) The approved benchmark engagements (docs/AUTO-RESOLVE-BENCHMARKS.md) as data: each benchmark is one or more
// cases (S1 and S1b, L1a to L1c ...), each a BattlePlan of real units from the game unit snapshot (SnapshotCatalog, step 1) with the
// loadouts the list names, where the battle starts (a band of WeaponExchange.BandNm), and the metrics with their approved ranges.
// BenchmarkRunner fights each case 1,000 times (seeds 0-999) through today's AutoResolve.Resolve and prints a scoreboard. (0.26, step 8)
// Hard tests since step 8 tuned them in (BenchmarkHardTests): every metric not Pending, and every invariant, must pass.
//
// A metric today's engine or its Outcome can't give (detection, breaking off, "went home", which salvo hit what) is declared NotYet with
// the build step that brings it: shown "N/A until step N", never faked. A set-up the engine or BattlePlan can't express as approved (a
// start at 60 nm, EMCON, an order to evade) is built as closely as it can be and its gap is listed on the scoreboard (Case.Gaps).
internal sealed class Benchmark
{
    public string Id, Title;
    public readonly List<BenchCase> Cases = new List<BenchCase>();
}

internal sealed class BenchCase
{
    // "S1b"; the snapshot year (1985: East Asia and Red Tide; 1972: Atlantic).
    public string Id;
    public int Year = 1985;
    public string Title;
    // The plan, built anew for each pass (the swap of I6 changes its engagement).
    public Func<IUnitCatalog, BattlePlan> Build;
    // Where it starts (WeaponExchange.BandNm's index: 0 the 100 nm band) and whether ships fly their air groups (AutoResolve.Resolve's
    // `launch`; false where the benchmark says no aircraft or helicopter aloft).
    public int FirstBand;
    public bool Launch = true;
    public readonly List<BenchMetric> Metrics = new List<BenchMetric>();
    // How the case differs from the approved set-up, a line each.
    public readonly List<string> Gaps = new List<string>();
    // (I5) Units the game's files make mobile ([General] IsMobile=True) and weapons that strike installations only (LandAttackCapability
    // Installation): neither is in the snapshot yet (step 1 reads Land and LandInstallation, not mobility), so the cases name them, from
    // the files and the approved list.
    public static readonly HashSet<string> Mobile = new HashSet<string> { "wp_sa-8_launcher", "wp_zsu-57", "wp_mbt_t-72a" };
    public static readonly HashSet<string> InstallationOnly = new HashSet<string> { "usn_rgm-109c" };

    // No ship flies its air group (Resolve's `launch` off): a benchmark with no helicopter or wing aloft.
    public BenchCase NoAirGroups()
    {
        Launch = false;
        return this;
    }

    public BenchCase Gap(string text)
    {
        Gaps.Add(text);
        return this;
    }

    // Where the approved set-up starts the battle. (0.26, auto-resolve step 6; the benchmarks' decision: "off-band starts become real
    // distances in step 6") The plan's units get places (Place): the player's side ("blue" as built) at one point, the other side `nm` east
    // of it, each side's aircraft with it, a dispersed side's ships (BattlePlan.Dispersed) DispersedNm apart in a line north; the exchange
    // then fights from the real separation (WeaponExchange.Schedule: a 60 nm start 60/40/25/12/3, a 300 nm one with the opening band at
    // 200 when it opens, else from 100), every shooter at its own distance. A plan with no ship, submarine or unit ashore on one side (an air
    // fight) has no positions to speak of: it is fought from the nearest standard band inside `nm` (FirstBand), a gap if that isn't `nm`.
    public const double DispersedNm = 10;
    public double? StartNm;

    public BenchCase StartAt(double nm)
    {
        FirstBand = FirstBandAt(nm);
        StartNm = nm;
        Func<IUnitCatalog, BattlePlan> build = Build;
        _unplaced = build;
        Build = catalog => Place(build(catalog), nm);
        return this;
    }

    // The nearest standard band inside `nm` (WeaponExchange.BandNm's index; beyond the last, the last).
    public static int FirstBandAt(double nm)
    {
        double[] bands = WeaponExchange.BandNm;
        int first = Array.FindIndex(bands, b => b <= nm + 1e-9);
        return first < 0 ? bands.Length - 1 : first;
    }

    // ((0.26, auto-resolve test menu: benchmarks at the approved start or 200/100/60/40/25/12) The plan as built before
    // StartAt placed it, and the same plan started `nm` apart instead (Place, as StartAt does; an air fight is fought from FirstBandAt(nm)).
    private Func<IUnitCatalog, BattlePlan> _unplaced;

    public BattlePlan BuildAt(IUnitCatalog catalog, double nm) => _unplaced == null ? Build(catalog) : Place(_unplaced(catalog), nm);

    // Whether a plan has places to fight at (a ship, submarine or unit ashore on each side): AutoResolve.Resolve is then called from band 0,
    // its schedule from the real separation.
    public static bool Real(BattlePlan plan) =>
        plan.Units.Where(u => u.Kind != BattleUnitKind.Aircraft && u.Kind != BattleUnitKind.Field).Select(u => u.SideId).Distinct().Count() > 1;

    private static BattlePlan Place(BattlePlan plan, double nm)
    {
        // (An air fight, or a raid on ships: no places, all at one point as before, its aircraft in from the first band; a dispersed convoy's
        // ships (C2) DispersedNm apart in a line north of that point, so that each one's point defence covers only itself.)
        if (!Real(plan))
        {
            int apart = 0;
            if (plan.Dispersed)
                foreach (BattleUnit ship in plan.Units.Where(u => u.Kind == BattleUnitKind.Ship))
                    ship.Position = GeoPoint.Offset(ship.Position, 0, DispersedNm * apart++);
            return plan;
        }
        var origin = new GeoPoint(20, 130);
        string player = plan.Engagement.PlayerSideId;
        GeoPoint enemy = GeoPoint.Offset(origin, 90, nm);
        int spread = 0;
        foreach (BattleUnit unit in plan.Units)
        {
            GeoPoint at = unit.SideId == player ? origin : enemy;
            if (plan.Dispersed && unit.SideId == player && unit.Kind == BattleUnitKind.Ship)
                at = GeoPoint.Offset(at, 0, DispersedNm * spread++);
            unit.Position = at;
        }
        return plan;
    }

    public BenchCase Rate(string name, double min, double max, Func<BenchRun, bool> holds, string note = null) =>
        Add(new BenchMetric { Name = name, Min = min, Max = max, Percent = true, Value = r => holds(r) ? 1 : 0, Note = note });

    public BenchCase Mean(string name, double min, double max, Func<BenchRun, double> value, string note = null) =>
        Add(new BenchMetric { Name = name, Min = min, Max = max, Value = value, Note = note });

    // A mean in percentage points (N4's "ship-loss rate blue - red"): I6 compares it like a rate, and it is measured again on the fight with
    // the sides swapped, as its own line ("after the swap"), against the same range.
    public BenchCase Points(string name, double min, double max, Func<BenchRun, double> value, string note = null) =>
        Add(new BenchMetric { Name = name, Min = min, Max = max, Value = value, InPoints = true, Note = note });

    // A metric of what `shooters` fired. (Step 2: Outcome.Fired left out what a unit lost in the battle fired, D5, so it was measured over
    // the runs where they all survived only, "N/A until step 3" under BenchmarkRunner.MinSample of them; (0.26, step 3) D5 fixed, it is
    // measured over every run.)
    public BenchCase FireRate(string name, double min, double max, Func<BenchRun, IEnumerable<BattleUnit>> shooters, Func<BenchRun, bool> holds, string note = null) =>
        Add(new BenchMetric { Name = name, Min = min, Max = max, Percent = true, Value = r => holds(r) ? 1 : 0, Shooters = shooters, Note = note });

    // (0.26, auto-resolve step 7) A rate over the runs `when` holds of (judged on BenchmarkRunner.MinSample of them at least).
    public BenchCase RateWhen(string name, double min, double max, Func<BenchRun, bool> when, Func<BenchRun, bool> holds, string note = null) =>
        Add(new BenchMetric { Name = name, Min = min, Max = max, Percent = true, Value = r => holds(r) ? 1 : 0, When = when, Note = note });

    public BenchCase FireMean(string name, double min, double max, Func<BenchRun, IEnumerable<BattleUnit>> shooters, Func<BenchRun, double> value) =>
        Add(new BenchMetric { Name = name, Min = min, Max = max, Value = value, Shooters = shooters });

    // Approved, but not measurable on today's engine: the step that makes it so. `range`: the approved range as the list words it.
    // `info`: a related figure today's Outcome does give, shown for information only (judged by nothing).
    public BenchCase NotYet(string name, string range, int step, string why, Func<BenchRun, double> info = null, bool infoPercent = true) =>
        Add(new BenchMetric { Name = name, RangeText = range, Step = step, Why = why, Value = info, Percent = infoPercent });

    // Approved, but settled by another engine than AutoResolve today (a base strike's runway: Sim/BaseStrikes): no build step yet.
    public BenchCase NotHere(string name, string range, string why) =>
        Add(new BenchMetric { Name = name, RangeText = range, Step = -1, Why = why });

    // ((0.26, step 8) The metric just added stays pending: out of range, it shows PENDING (with `why`), not FAIL.)
    public BenchCase Pending(string why)
    {
        Metrics[Metrics.Count - 1].Pending = why;
        return this;
    }

    private BenchCase Add(BenchMetric metric)
    {
        Metrics.Add(metric);
        return this;
    }
}

internal sealed class BenchMetric
{
    public string Name, Note;
    // A rate (a percentage of runs: Value 0 or 1) or a mean a run; within [Min, Max] (Max infinite: no upper bound).
    public bool Percent;
    // (Points) A mean in percentage points: compared by I6, and measured after the swap too.
    public bool InPoints;
    public double Min, Max;
    public Func<BenchRun, double> Value;
    // (FireRate, FireMean) The units whose fire it counts. (Step 2: measured on the runs they all survived, since Outcome.Fired left out
    // what the lost fired; (0.26, step 3) D5 fixed, every run counts.)
    public Func<BenchRun, IEnumerable<BattleUnit>> Shooters;
    // ((0.26, auto-resolve step 7) A rate over some runs only, RateWhen: "when any survives".)
    public Func<BenchRun, bool> When;
    // Not measurable yet (Step > 0): the approved range in words, the step that brings it and why not now.
    public string RangeText, Why;
    public int Step;
    // ((0.26, auto-resolve step 8: failing ones stay pending) Why a metric still out of its range is pending (the
    // scoreboard's PENDING, not a hard failure of BenchmarkHardTests); null for a hard one.
    public string Pending;

    public bool Measured => Step == 0;

    public string Range
    {
        get
        {
            if (!Measured)
                return RangeText;
            string unit = Percent ? " %" : "";
            if (double.IsPositiveInfinity(Max))
                return Min > 0 && Min < 0.01 ? "> 0" : $">= {Min:0.##}{unit}";
            return Min == Max ? $"{Min:0.##}{unit}" : Min < 0 ? $"{Min:0.##} to {Max:0.##}{unit}" : $"{Min:0.##}-{Max:0.##}{unit}";
        }
    }
}

// One resolution of a case: its plan and outcome, and what the metrics ask of them.
internal sealed class BenchRun
{
    public BattlePlan Plan;
    public AutoResolve.Outcome Outcome;
    public IUnitCatalog Catalog;
    // ((0.26, step 5) Its seed: D3a fights it again without the weather.)
    public int Seed;

    public IEnumerable<BattleUnit> Of(string side, string ini = null) =>
        Plan.Units.Where(u => u.SideId == side && (ini == null || u.UnitIni == ini) && u.Kind != BattleUnitKind.Field);

    public bool Lost(BattleUnit unit) => Outcome.Destroyed.Contains(unit.Tag);

    public int Lost(string side, string ini = null) => Of(side, ini).Count(Lost);

    public int LostWhere(string side, Func<BattleUnit, bool> which) => Of(side).Where(which).Count(Lost);

    // Hit in this battle: lost, or with more damage than it came in with (a ship; a unit ashore or aircraft hit is lost).
    public bool Hit(BattleUnit unit) => Lost(unit) || Outcome.Damage.TryGetValue(unit.Tag, out double d) && d > (unit.Hull?.Damage ?? 0) + 1e-9;

    public int Hit(string side, string ini = null) => Of(side, ini).Count(Hit);

    public int HitWhere(string side, Func<BattleUnit, bool> which) => Of(side).Where(which).Count(Hit);

    public BattleUnit Unit(string tag) => Plan.Units.Single(u => u.Tag == tag);

    // Rounds the side's units fired, of `ammo` (null: any) or of weapons `what` is true of. (Since step 3 the lost's fire too, D5; an air
    // wing's aircraft aren't units, so not theirs.)
    public int Fired(string side, string ammo = null, Func<WeaponSpec, bool> what = null, Func<BattleUnit, bool> by = null) =>
        Of(side).Where(u => by == null || by(u)).Sum(u => Outcome.Fired.TryGetValue(u.Tag, out var fired)
            ? fired.Where(f => (ammo == null || f.Key == ammo) && (what == null || what(BenchSpec.Of(Catalog, f.Key)))).Sum(f => f.Value)
            : 0);

    public bool FiredAny(BattleUnit unit) => Outcome.Fired.TryGetValue(unit.Tag, out var fired) && fired.Values.Sum() > 0;

    // (0.26, auto-resolve step 5) Whether the other side detected the unit in the battle (a Detected event of the log), and in which band
    // first (int.MaxValue: never).
    public bool Detected(BattleUnit unit) => FirstDetected(unit) < int.MaxValue;

    public int FirstDetected(BattleUnit unit) =>
        Outcome.Log?.UnitOf(unit.Tag) is LogUnit u
            ? Outcome.Log.Events.Where(e => e.Unit == u.Id && e.Kind == LogEventKind.Detected).Select(e => e.Band).DefaultIfEmpty(int.MaxValue).Min()
            : int.MaxValue;

    // (0.26, auto-resolve step 7) The first band (its log key) a unit had one of these events in (int.MaxValue: never).
    public int FirstEvent(BattleUnit unit, params LogEventKind[] kinds) =>
        Outcome.Log?.UnitOf(unit.Tag) is LogUnit u
            ? Outcome.Log.Events.Where(e => e.Unit == u.Id && kinds.Contains(e.Kind)).Select(e => e.Band).DefaultIfEmpty(int.MaxValue).Min()
            : int.MaxValue;

    // Whether a unit broke off in the battle: withdrew, went home or scattered.
    public bool BrokeOff(BattleUnit unit) => FirstEvent(unit, LogEventKind.BrokeOff, LogEventKind.Left, LogEventKind.Scattered) < int.MaxValue;

    // The first band (its log key) a salvo hit one of these units in (int.MaxValue: never).
    public int FirstHitOn(Func<BattleUnit, bool> which)
    {
        if (Outcome.Log == null)
            return int.MaxValue;
        var ids = new HashSet<int>(Plan.Units.Where(which).Select(u => Outcome.Log.UnitOf(u.Tag)).Where(u => u != null).Select(u => u.Id));
        return Outcome.Log.Salvos.Where(s => s.Results.Any(r => r.Fate == RoundFate.Hit && ids.Contains(r.Target))).Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();
    }

    // The first band a side fired a weapon at the other in (an attack: air-to-air, strike, missile, gun, torpedo, anti-submarine), and
    // `phase` only when given; int.MaxValue: never.
    public int FirstFire(string side, LogPhase? phase = null) =>
        Outcome.Log == null ? int.MaxValue
            : Outcome.Log.Salvos.Where(s => s.Shooter >= 0 && Outcome.Log.Units[s.Shooter].SideId == side && Attack(s.Phase) && (phase == null || s.Phase == phase))
                .Select(s => s.Band).DefaultIfEmpty(int.MaxValue).Min();

    private static bool Attack(LogPhase phase) =>
        phase == LogPhase.Air || phase == LogPhase.Strike || phase == LogPhase.Missile || phase == LogPhase.Gun || phase == LogPhase.Torpedo || phase == LogPhase.Asw;
}

// A weapon as the exchange fights it, the engine's own ground weapons included (WeaponExchange.LandWeapon is private: "ground-ssm",
// "ground-gun" and "ground-sam-<nm>", the weapons a unit ashore is given from its rating, Invasions.LandRating; since step 3 a coastal
// battery fires its file's missiles, "ground-ssm" only when its file has none): those as the engine makes them, any other the catalogue's.
internal static class BenchSpec
{
    public static bool Ground(string ammo) => ammo != null && ammo.StartsWith("ground-", StringComparison.Ordinal);

    public static WeaponSpec Of(IUnitCatalog catalog, string ammo)
    {
        if (!Ground(ammo))
            return catalog.Weapon(ammo);
        if (ammo == "ground-ssm")
            return new WeaponSpec { Key = ammo, Category = AmmoCategory.Missile, Asuw = true, Primary = "ASuW", RangeNm = Invasions.MissileRangeNm, Power = 40 };
        if (ammo == "ground-gun")
            return new WeaponSpec { Key = ammo, Category = AmmoCategory.Gun, Asuw = true, Primary = "ASuW", RangeNm = Invasions.GunRangeNm, Power = 10 };
        double.TryParse(ammo.Substring(ammo.LastIndexOf('-') + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double nm);
        return new WeaponSpec { Key = ammo, Category = AmmoCategory.Missile, Aaw = true, Primary = "AAW", RangeNm = nm, Power = 10 };
    }
}

// Plans as the benchmarks build them: sides "blue" (the player unless a case says otherwise) and "red", units tagged
// "<side>-<ini>-<n>", all at one point (no places: Arrival has every unit in from the first band fought).
internal sealed class PlanBuilder
{
    private readonly BattlePlan _plan;
    private readonly IUnitCatalog _catalog;

    public PlanBuilder(IUnitCatalog catalog, string player = "blue")
    {
        _catalog = catalog;
        _plan = new BattlePlan { Engagement = new Engagement { Id = 1, PlayerSideId = player, EnemySideId = player == "blue" ? "red" : "blue" } };
    }

    public BattlePlan Plan => _plan;

    private string Tag(string side, string ini) => $"{side}-{ini}-{_plan.Units.Count(u => u.SideId == side && u.UnitIni == ini)}";

    // Surface ships (merchants too) and submarines, in their class's loadout of the snapshot's year; `hull`: given a hull of its own,
    // full, then changed (a damaged ship, a magazine part spent).
    public PlanBuilder Ships(string side, string ini, int count = 1, Action<Hull> hull = null)
    {
        for (int i = 0; i < count; i++)
        {
            // ((0.26, auto-resolve step 5) Radiating, the approved set-ups' "detected" start, unless a case puts a side in EMCON: Silent.
            // Without it the player's ships would start silent, the engine's rule, and every case would test EMCON.)
            var unit = new BattleUnit
            {
                Tag = Tag(side, ini), SideId = side, UnitIni = ini,
                Kind = _catalog.IsSubmarine(ini) ? BattleUnitKind.Submarine : BattleUnitKind.Ship,
                Silent = false,
            };
            if (hull != null)
            {
                unit.Hull = new Hull { Id = -1 - _plan.Units.Count, UnitIni = ini, Name = ini };
                Logistics.Fill(unit.Hull, _catalog.Ship(ini));
                hull(unit.Hull);
            }
            _plan.Units.Add(unit);
        }
        return this;
    }

    public PlanBuilder Aircraft(string side, string ini, int count, string loadout)
    {
        // (A loadout the type hasn't would silently fly its first: AircraftSpec.Loadout.)
        if (!_catalog.Aircraft(ini).Loadouts.Any(l => l.Name == loadout))
            throw new ArgumentException($"{ini} has no loadout {loadout}");
        for (int i = 0; i < count; i++)
            _plan.Units.Add(new BattleUnit { Tag = Tag(side, ini), SideId = side, UnitIni = ini, Kind = BattleUnitKind.Aircraft, LoadoutName = loadout });
        return this;
    }

    // Units ashore: the engine arms them from their rating (Invasions.LandRating), as in a landing; (step 3) a coastal missile battery
    // with its file's missiles (WeaponExchange.BatteryMissiles), full (no BattleUnit.LandSpent).
    public PlanBuilder Land(string side, string ini, int count = 1)
    {
        _catalog.Ship(ini);
        for (int i = 0; i < count; i++)
            _plan.Units.Add(new BattleUnit { Tag = Tag(side, ini), SideId = side, UnitIni = ini, Kind = BattleUnitKind.Land, BaseId = "benchmark" });
        return this;
    }

    // An air base (BattleUnitKind.Field): no weapons, never fought by the exchange.
    public PlanBuilder Field(string side, string ini)
    {
        _plan.Units.Add(new BattleUnit { Tag = Tag(side, ini), SideId = side, UnitIni = ini, Kind = BattleUnitKind.Field, BaseId = "benchmark" });
        return this;
    }

    // (0.26, auto-resolve step 5) A side's ships in EMCON (BattleUnit.Silent), radars off from the start.
    public PlanBuilder Silent(string side)
    {
        foreach (BattleUnit unit in _plan.Units.Where(u => u.SideId == side && u.Kind == BattleUnitKind.Ship))
            unit.Silent = true;
        return this;
    }


    public PlanBuilder With(Action<BattlePlan> change)
    {
        change(_plan);
        return this;
    }
}
