using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The performance harness (0.22): the real East Asia 1985 campaign with its real sea
// routing, run step by step as the game runs it (CampaignSim.Advance), blue the player giving no orders and its contacts
// auto-resolved. It reports times, allocations and route searches; it asserts nothing (the figures depend on the
// machine). Run only when asked: PERF=1 dotnet run --project tests/Core.Tests -c Release PerfTests
// (STEPSEC: the step in campaign seconds, 60 by default, the longest the game takes, 0.0167 a frame at x1; DAYS: 10;
// PLAYER: blue; WARM=1: the code run once first; LOOKOUT=0: contacts looked for without Battles.Lookout).
internal static class PerfTests
{
    // The test catalogue with its specs kept (the game's catalogue keeps them; FixedCatalog makes new ones every call); (0.22 R4)
    // with the game's displacements, roles, hulls and flags (HistoricalStartTests.GameHulls), so that the patrol craft
    // and the fields' sorties are what the game has.
    private sealed class Cached : IUnitCatalog
    {
        private readonly HistoricalStartTests.GameHulls _f = new HistoricalStartTests.GameHulls();
        private readonly Dictionary<string, AircraftSpec> _a = new Dictionary<string, AircraftSpec>();
        private readonly Dictionary<string, ShipSpec> _s = new Dictionary<string, ShipSpec>();
        public AircraftSpec Aircraft(string u) => _a.TryGetValue(u, out AircraftSpec x) ? x : _a[u] = _f.Aircraft(u);
        public ShipSpec Ship(string u) => _s.TryGetValue(u, out ShipSpec x) ? x : _s[u] = _f.Ship(u);
        public bool IsSubmarine(string u) => _f.IsSubmarine(u);
        public string DisplayName(string u) => _f.DisplayName(u);
        public double ShipSpeedKnots(string u) => _f.ShipSpeedKnots(u);
        public string AmmoName(string a) => _f.AmmoName(a);
        public AmmoCategory AmmoCategory(string a) => _f.AmmoCategory(a);
        public WeaponSpec Weapon(string n) => _f.Weapon(n);
    }

    private static bool Asked => Environment.GetEnvironmentVariable("PERF") == "1";

    private static double Env(string name, double otherwise) =>
        double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : otherwise;

    private static (CampaignSim Sim, NavGrid Nav) Open(string player)
    {
        var sw = Stopwatch.StartNew();
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(def.bounds, TestPaths.Heightmap), def.bounds);
        var catalog = new Cached();
        CampaignState state = StateFactory.Create(def, catalog, new StartOptions { PlayerSideId = player });
        Console.WriteLine($"  loaded in {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        int routes = nav.Routes;
        var sim = new CampaignSim(state, nav, catalog);
        sim.Open();
        Console.WriteLine($"  CampaignSim + Open: {sw.ElapsedMilliseconds} ms, {nav.Routes - routes} routes, {nav.Searches} searches");
        return (sim, nav);
    }

    // The real campaign's sea routing (East Asia 1985, not the tests' frozen copy), made once.
    private static NavGrid _realNav;

    // A new campaign of the real East Asia 1985 (its own copy of campaign.json), opened (its convoys at sea), blue the
    // player: for the tests that need its catalogue or a war going on (PerformanceReviewTests).
    internal static CampaignSim RealCampaign()
    {
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        _realNav ??= new NavGrid(Heightmap.Load(def.bounds, TestPaths.Heightmap), def.bounds);
        var catalog = new Cached();
        var sim = new CampaignSim(StateFactory.Create(def, catalog, new StartOptions { PlayerSideId = "blue" }), _realNav, catalog);
        sim.Open();
        return sim;
    }

    // A contact settled as the player's auto-resolve window does it.
    internal static void AutoResolveContact(CampaignSim sim)
    {
        Engagement e = sim.State.PendingEngagement;
        var deployment = new Deployment();
        foreach (Mover mv in e.Contacts.Where(c => c.SideId == e.PlayerSideId))
        {
            if (mv is TaskForce tf)
                deployment.TaskForces.Add(tf);
            else if (mv is Flight fl)
                deployment.Flights.Add(fl);
        }
        BattlePlan plan = sim.Battles.Plan(e, deployment);
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, sim.Catalog, unchecked(e.Id * 7919));
        sim.Battles.Apply(plan, outcome.Destroyed, outcome.Hours, outcome.Fired, autoResolved: true, damage: outcome.Damage);
        sim.State.PendingEngagement = null;
    }

    // DAYS campaign days in STEPSEC steps: per step time (mean, p50, p99, max), allocation, collections, route searches,
    // and once a day the campaign's size and how long a save takes.
    public static void CampaignDays()
    {
        if (!Asked)
            return;
        double stepSec = Env("STEPSEC", 60), days = Env("DAYS", 10);
        string player = Environment.GetEnvironmentVariable("PLAYER") ?? "blue";
        Console.WriteLine($"PerfTests: {days} days of {stepSec} s steps, {player} the player");
        // (WARM=1: a campaign opened and stepped twice first, so that the first steps measured are not the code's first run.)
        if (Environment.GetEnvironmentVariable("WARM") == "1")
        {
            CampaignSim warm = Open(player).Sim;
            warm.Advance(warm.State.Now.AddSeconds(stepSec));
            warm.Advance(warm.State.Now.AddSeconds(stepSec));
        }
        var (sim, nav) = Open(player);
        CampaignState state = sim.State;
        // (LOOKOUT=0: Battles.Detect looks at every pair every step, as before 0.22.)
        sim.Battles.Lookout = Environment.GetEnvironmentVariable("LOOKOUT") != "0";
        var times = new List<double>();
        var slowest = new List<(double Ms, DateTime At)>();
        long allocated = 0, worstAlloc = 0;
        int gc0 = GC.CollectionCount(0), gc2 = GC.CollectionCount(2), battles = 0, routes = nav.Routes, searches = nav.Searches;
        DateTime start = state.Now, end = state.Now.AddDays(days);
        double nextDay = 1;
        var wall = Stopwatch.StartNew();
        while (state.Now < end)
        {
            long a0 = GC.GetAllocatedBytesForCurrentThread(), t0 = Stopwatch.GetTimestamp();
            sim.Advance(state.Now.AddSeconds(stepSec));
            double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            times.Add(ms);
            if (ms > 20)
                slowest.Add((ms, state.Now));
            long a = GC.GetAllocatedBytesForCurrentThread() - a0;
            allocated += a;
            worstAlloc = Math.Max(worstAlloc, a);
            state.Messages.Clear();
            if (state.PendingEngagement != null)
            {
                battles++;
                AutoResolveContact(sim);
            }
            state.PendingMerge = null;
            if ((state.Now - start).TotalDays >= nextDay)
            {
                var sw = Stopwatch.StartNew();
                string json = CampaignSave.Write(state, new CampaignSave.Header { CampaignId = state.Definition.Id, Name = "perf" });
                Console.WriteLine($"  day {nextDay,3}: {state.TaskForces.Count(t => t.AtSea)} groups at sea, {state.Flights.Count} flights, {battles} battles, "
                                  + $"routes {nav.Routes - routes}, searches {nav.Searches - searches}, save {json.Length / 1024} KB in {sw.ElapsedMilliseconds} ms");
                nextDay++;
            }
        }
        times.Sort();
        int n = times.Count;
        Console.WriteLine($"  {n} steps in {wall.ElapsedMilliseconds} ms: mean {times.Average():0.000} ms, p50 {times[n / 2]:0.000}, p99 {times[(int)(n * 0.99)]:0.000}, max {times[n - 1]:0.0} ms");
        Console.WriteLine($"  allocated {allocated / (double)n / 1024:0.0} KB a step (worst {worstAlloc / 1024} KB); collections gen0 {GC.CollectionCount(0) - gc0}, gen2 {GC.CollectionCount(2) - gc2}");
        Console.WriteLine($"  routes {nav.Routes - routes}, A* searches {nav.Searches - searches}");
        Console.WriteLine($"  steps over 20 ms: {slowest.Count}" + (slowest.Count == 0 ? "" : ", the slowest "
                          + string.Join(", ", slowest.OrderByDescending(s => s.Ms).Take(6).Select(s => $"{s.Ms:0} ms at {s.At:MM-dd HH:mm}"))));
    }

    // (0.23) SeaWays, the deep-water ways for the AI's ships in a battle. Battles.Plan runs for the auto-resolve and the estimates
    // too, so a contact may ask for a battle's ways (some 20) more than once. From every port's egress 100 nm out on 8 bearings,
    // and 400 pairs 20-120 nm apart from open water round Japan, Korea, China and Taiwan, each asked twice (the second time kept):
    // times, searches, holds and points. The budget: a battle's 20 ways under 50 ms at the slowest 1 %.
    // PERF=1 dotnet run --project tests/Core.Tests -c Release PerfTests.SeaWays
    public static void SeaWaysRoutes()
    {
        if (!Asked)
            return;
        CampaignDefinition def = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        NavGrid nav = _realNav ??= new NavGrid(Heightmap.Load(def.bounds, TestPaths.Heightmap), def.bounds);
        var pairs = new List<(GeoPoint From, GeoPoint To)>();
        foreach (BaseDefinition b in def.bases.Where(b => b.kind != BaseKind.AirBase))
            if (Orders.Egress(nav, new GeoPoint(b.lat, b.lon), out _) is GeoPoint egress)
                for (int bearing = 0; bearing < 360; bearing += 45)
                    pairs.Add((egress, GeoPoint.Offset(egress, bearing, 100)));
        var rng = new Random(23);
        for (int added = 0; added < 400;)
        {
            var from = new GeoPoint(20 + rng.NextDouble() * 25, 117 + rng.NextDouble() * 28);
            if (!nav.IsOpenWater(from))
                continue;
            pairs.Add((from, GeoPoint.Offset(from, rng.NextDouble() * 360, 20 + rng.NextDouble() * 100)));
            added++;
        }
        // (The code run once first, on a way not measured.)
        SeaWays.Route(nav, new GeoPoint(24.0, 119.4), new GeoPoint(24.0, 122.6), maxNm: 400);
        Console.WriteLine($"PerfTests: SeaWays, {pairs.Count} ways");
        foreach (string pass in new[] { "first", "kept" })
        {
            var times = new List<double>();
            int held = 0, points = 0, most = 0, searches = SeaWays.Counts(nav).Searches;
            foreach (var (from, to) in pairs)
            {
                long t0 = Stopwatch.GetTimestamp();
                List<GeoPoint> way = SeaWays.Route(nav, from, to, out bool h);
                times.Add((Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency);
                held += h ? 1 : 0;
                points += way.Count;
                most = Math.Max(most, way.Count);
            }
            times.Sort();
            int n = times.Count;
            double p99 = times[(int)(n * 0.99)];
            Console.WriteLine($"  {pass}: mean {times.Average():0.000} ms, p50 {times[n / 2]:0.000}, p99 {p99:0.000}, max {times[n - 1]:0.00} ms; "
                              + $"{SeaWays.Counts(nav).Searches - searches} searches, {held} held, {points / (double)n:0.0} points a way (most {most}); "
                              + $"a battle's 20 at the p99 {20 * p99:0.0} ms (budget 50)");
        }
    }
}
