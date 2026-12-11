using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.BattleAI;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using SeaPower;
using UnityEngine;

namespace DynamicCampaignMod.Game.Battle
{
    internal static partial class BattleSession
    {
        // --- The helm (0.25, Battle AI overhaul, package L1: pathfinding to steer the formation) --
        // With the battle AI on (its option: _commanded set; never in a classic battle, nor once its surface part is given back), every
        // movement order of its goes through the helm (Core/BattleAI/FormationHelm) on the battle's grid (Core/Geo/BattleGrid), each part in
        // its own try (HelmPart: on a failure the helm lets go of all it holds, ReleaseHelm, and the orders sail their ways as before):
        // - The grid: built off the main thread (Task.Run: the game's seabed round the battle, Seabed.DepthM, read by its file window's lock,
        //   SeabedFiles; the campaign's heightmap beyond, NavGrid.DepthM, a read of an array), its window sized to where the battle's ships
        //   are (BattleGrid.WindowFor); a slice of HelmSamplesPerFrame pixels a frame near the computer's ships read on the game's own terrain
        //   (WaterAt, as the keel watch's), those whose water differs for a ship or a boat from the grid's kept (HelmOverrides) and the grid
        //   rebuilt with them off the main thread, every HelmRebuildSeconds at most: the router and the keel watch see the same water. A
        //   steered leader within HelmSlideEdgeNm of the window's edge: a new window round the battle's ships (HelmSlideSeconds apart).
        // - Ways (HelmSteer: the commander's moves, withdrawals and returns, H's rendezvous, screens and feints (moves), I's ships sent home,
        //   D's submarines' hops, holds and returns): the way as BattleRoutes or RouteSub gave it planned on the grid for the formation's
        //   width (FormationRadiusNm: its stations as the game has them, before any drawing in), at once when every leg is straight or known
        //   (HelmCache), else the way given meanwhile as before and the search run off the main thread (Task.Run), its way given when it lands
        //   (HelmFrame, the next frames) if its unit still sails that way (StillOurs) and is free (Busy, SubBusy); routed through water
        //   only half or a lone ship's width wide, the formation drawn in (HelmNarrow: its stations in the same proportion, a column astern
        //   in the narrowest water; FormationHelm.Narrowed) and given back once the water ahead is open again (FormationHelm.OpenAgain).
        // - Courses (HelmCourse: a course order looked along ±90°, a defensive turn ±30° and refused with nothing clear); every look the
        //   courses the commander holds looked along again, turned off shallows, a defensive one let go with nothing clear (HelmCourses).
        // - Stations (HelmReach): a decoy picket's and the threat-axis stations as far out on their bearings as the water lets them, placed
        //   again as their leader moves.
        // - Every HelmLookSeconds, each way the helm gave: its leader gone or no longer leading, the way given again to the group's new leader;
        //   its next legs crossing shallows on the grid (new samples), planned again from where it is.
        // - Every HelmWatchSeconds, the computer's leaders it doesn't command (landings, convoys, the triggers' ways): a scripted way whose
        //   next legs cross shallows has those legs planned on the grid and its waypoints spliced, the mission's own kept (HelmWatch).
        // - (The game's PerformingAirOps state and FlightDeck, 0.8.6) A carrier on air operations (its deck
        //   with a task that isn't RTB, a cool-down nor a pending launch) steers its CourseCommand only, never its waypoints; with none it
        //   holds the heading it has (`new SetCourse(Heading)`), and nulls it once when a fixed-wing aircraft's deck task starts. No wind is
        //   looked at (its wind direction is never read). So a computer carrier leading by waypoints is given a course of ours, the bearing
        //   of its next waypoint, every HelmAirOpsSeconds (HelmAirOps): it sails its way on air
        //   operations, its escorts with it. Never over another course (the commander's, the keel watch's, a convoy turn's); the state
        //   nulls it as it ends (onExit), and the helm lets go of one still held outside it.
        // - The keel watch stays the last resort: a wingman of a computer leader heading into shallows has its formation drawn in instead
        //   (not a convoy's), a steered leader is planned again; unless the shallows are within KeelImminentNm or under it.
        // - Every HelmTraceMinutes of the battle, each computer leader's state, heading, next waypoint and who it is, logged (HelmTrace).
        private const string HelmPart = "the battle AI's pathfinding helm (its grid, routed ways, formations drawn in)";
        private const float HelmLookSeconds = 15, HelmWatchSeconds = 60, HelmAirOpsSeconds = 5, HelmTraceMinutes = 5, HelmRebuildSeconds = 20,
                            HelmSlideSeconds = 60, HelmReplanSeconds = 60, HelmNarrowHoldSeconds = 120;
        private const int HelmSamplesPerFrame = 48, HelmSampleStepsPerFrame = 600, HelmMostSampled = 400000, HelmReplansTold = 3;
        private const double HelmSampleNm = 4, HelmSlideEdgeNm = 25, KeelImminentNm = 1, HelmReachMoveNm = 0.5, HelmMovedOnNm = 1, HelmSameEndNm = 0.5;
        private const string HelmPoint = "Helm";

        private enum HelmUse { Leader, SentHome, Boat, Watched }

        private sealed class HelmPlan
        {
            public ObjectBase Unit;
            public string Name;
            public int GroupId = -1;
            public HelmUse Kind;
            public HelmGoal Goal;
            public int Telegraph;
            public double FullR;
            public Task<HelmRoute[]> Job;
            // Where its unit was when its search started (a route landing after it has moved on is given from where it is then).
            public GeoPoint JobFrom;
            public HelmRoute[] Landed;
            public List<GeoPoint> Applied;
            public float LastReplan = float.MinValue;
            // Planned again how often; given up (no way at any width: its way as it is, the keel watch the last resort).
            public int Replans;
            public bool GaveUp;
            // (Watched) the waypoints it had when its legs were sent to the router, and how many of them were re-planned.
            public List<WaypointData> Kept;
            public int Legs;
        }

        // A formation drawn in: its stations as the formation had them, the radius they are drawn to, whether in a column.
        private sealed class HelmNarrowing
        {
            public ObjectBase Leader;
            public string Name;
            public double RadiusNm, FullR;
            public bool Column;
            // (When it was last drawn in: kept so HelmNarrowHoldSeconds at least, no drawing in and giving back at each look.)
            public float Since;
            public readonly Dictionary<SeaPower.Station, Vector3> Originals = new Dictionary<SeaPower.Station, Vector3>();
        }

        private static volatile BattleGrid _helmGrid;
        private static Task<BattleGrid> _helmBuild;
        private static float _helmBuildStarted;
        private static int _helmVersion, _helmDirty, _helmRoutes, _helmSearches, _helmSplices, _helmNarrowings;
        private static float _helmRebuildAt, _helmSlideAt, _helmNextLook = -1, _helmNextWatch = -1, _helmNextAirOps = -1, _helmNextTrace = -1;
        private static bool _helmReleased, _helmTold;
        private static HelmCache _helmCache = new HelmCache();
        private static readonly Dictionary<long, float> HelmOverrides = new Dictionary<long, float>();
        private static readonly HashSet<long> HelmSampled = new HashSet<long>();
        private static readonly List<GeoPoint> HelmSampleCentres = new List<GeoPoint>();
        private static int _sampleCentre, _sampleCell;
        private static readonly Dictionary<ObjectBase, HelmPlan> HelmPlans = new Dictionary<ObjectBase, HelmPlan>();
        private static readonly Dictionary<UnitFormation, HelmNarrowing> HelmNarrowed = new Dictionary<UnitFormation, HelmNarrowing>();
        private static readonly Dictionary<ObjectBase, SetCourse> AirOpsCourses = new Dictionary<ObjectBase, SetCourse>();
        private static readonly Dictionary<ObjectBase, string> HelmWatchTried = new Dictionary<ObjectBase, string>();
        private static readonly Dictionary<ObjectBase, float> HelmCourseTold = new Dictionary<ObjectBase, float>();
        // (HelmCourses) The course the commander asked for, of each of its courses the helm turned off shallows.
        private static readonly Dictionary<SetCourse, double> HelmIntended = new Dictionary<SetCourse, double>();
        private static readonly HashSet<string> HelmTold = new HashSet<string>();
        private static readonly HashSet<string> DeckUnplannedTold = new HashSet<string>();
        // (Defend) The groups told their defensive turn runs into shallows, till one is taken.
        private static readonly HashSet<int> DefendShallowTold = new HashSet<int>();

        // The helm drives: the battle AI on, its surface part its own, its members there.
        // (Our mission: read at each look, IsOurMission compares paths, not each frame.)
        private static bool HelmOn => _commanded != null && !_fellBack && !_surfaceReleased && Plan != null && _helmMission && !HasFailed(HelmPart)
                                      && GameFacts.Has(GameFacts.BattleAiHelm) && GameFacts.Has(GameFacts.BattleAiHelmPaths);
        private static bool _helmMission;

        // (ResetCommander) A battle starts or ends: all forgotten (no game call: its units may be gone); a search still running is never
        // landed (its plan is gone with HelmPlans), a grid still building never taken (_helmBuild dropped).
        private static void ResetHelm()
        {
            _helmGrid = null;
            _helmBuild = null;
            _helmVersion = _helmDirty = _helmRoutes = _helmSearches = _helmSplices = _helmNarrowings = 0;
            _helmRebuildAt = _helmSlideAt = 0;
            _helmNextLook = _helmNextWatch = _helmNextAirOps = _helmNextTrace = -1;
            _helmReleased = _helmTold = _helmMission = false;
            _helmGridCentre = null;
            _helmCache = new HelmCache();
            GridRouter.Release();
            HelmOverrides.Clear();
            HelmSampled.Clear();
            HelmSampleCentres.Clear();
            _sampleCentre = _sampleCell = 0;
            HelmPlans.Clear();
            HelmNarrowed.Clear();
            AirOpsCourses.Clear();
            HelmWatchTried.Clear();
            HelmCourseTold.Clear();
            HelmIntended.Clear();
            HelmTold.Clear();
            DeckUnplannedTold.Clear();
            DefendShallowTold.Clear();
        }

        // Every way and course it holds let go, every formation it drew in given back; once (the helm failed, or its battle AI's surface
        // part was given back). Each in its own try.
        private static void ReleaseHelm(string why)
        {
            if (_helmReleased)
                return;
            _helmReleased = true;
            bool holding = _helmGrid != null || HelmPlans.Count > 0 || HelmNarrowed.Count > 0 || AirOpsCourses.Count > 0;
            HelmPlans.Clear();
            foreach (HelmNarrowing narrowing in HelmNarrowed.Values.ToList())
                try { RestoreNarrowing(narrowing, null); } catch (Exception e) { Failed("giving back a formation the helm drew in", e); }
            HelmNarrowed.Clear();
            foreach (var held in AirOpsCourses.ToList())
                try
                {
                    if ((object)held.Key != null && !held.Key.IsDestroyed && ReferenceEquals(held.Key.CourseCommand.Value, held.Value))
                        held.Key.CourseCommand.Value = null;
                }
                catch (Exception e) { Failed("letting go of a carrier's course on air operations", e); }
            AirOpsCourses.Clear();
            if (holding)
                Plugin.Log.LogInfo($"Battle AI: the helm lets go ({why}): ways as before package L1 from here, the keel watch still looking.");
        }

        // --- Each frame (the Watcher): the grid built, sampled, rebuilt; the searches landed ------------------------------------------
        public static void HelmFrame()
        {
            if (Plan == null || !_loadDone || !Singleton<ObjectsManager>.InstanceExists())
                return;
            // (Any of its parts failed (here, or a course, reach or way asked of it from another lever): all it holds let
            // go, once.)
            if (HasFailed(HelmPart))
            {
                if (!_helmReleased)
                    try { ReleaseHelm("it failed"); } catch (Exception) { _helmReleased = true; }
                return;
            }
            if (!HelmOn)
            {
                if (_commanded != null && (_fellBack || _surfaceReleased) && (HelmPlans.Count > 0 || HelmNarrowed.Count > 0 || AirOpsCourses.Count > 0))
                    ReleaseHelm(_fellBack ? "the battle AI fell back" : "its surface part was given back");
                return;
            }
            try
            {
                HelmGridFrame();
                if (_helmGrid != null)
                {
                    HelmSample();
                    HelmLand();
                }
            }
            catch (Exception e)
            {
                Failed(HelmPart, e);
                ReleaseHelm("it failed");
            }
        }

        // The grid: the first built, a new one landed, a rebuild with new samples started.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmGridFrame()
        {
            if (_helmBuild != null)
            {
                if (!_helmBuild.IsCompleted)
                    return;
                Task<BattleGrid> done = _helmBuild;
                _helmBuild = null;
                if (done.IsFaulted || done.Result == null)
                {
                    Exception e = done.Exception?.GetBaseException() ?? new InvalidOperationException("no grid");
                    if (_helmGrid == null)
                        throw e;
                    Plugin.Log.LogWarning($"Battle AI: the helm's grid wasn't rebuilt ({e.Message}); the one it has kept.");
                    return;
                }
                bool first = _helmGrid == null;
                BattleGrid grid = done.Result;
                _helmGrid = grid;
                if (first || grid.Centre.Lat != (_helmGridCentre?.Lat ?? double.NaN) || grid.Centre.Lon != _helmGridCentre?.Lon)
                    Plugin.Log.LogInfo($"Battle AI: {BattleHours() * 60:0} min: the helm's grid {(first ? "built" : "moved")} round {grid.Centre}, {grid.HalfNm:0} nm each way "
                                       + $"({grid.Cols} x {grid.Rows} pixels of the game's seabed, {HelmOverrides.Count} of its terrain's samples over them), "
                                       + $"{(Time.realtimeSinceStartup - _helmBuildStarted) * 1000:0} ms off the main thread.");
                _helmGridCentre = grid.Centre;
                return;
            }
            if (_helmGrid == null)
            {
                // (The computer's own ships and the battle's point: never where the player's ships truly are.)
                List<GeoPoint> ships = HelmShips();
                if (ships.Count == 0)
                    return;
                ships.Add(Plan.Engagement.Point);
                var (centre, half) = BattleGrid.WindowFor(ships);
                StartGrid(centre, half, null);
                return;
            }
            if (_helmDirty > 0 && Time.unscaledTime >= _helmRebuildAt)
            {
                _helmDirty = 0;
                _helmRebuildAt = Time.unscaledTime + HelmRebuildSeconds;
                StartGrid(_helmGrid.Centre, _helmGrid.HalfNm, _helmGrid);
            }
        }

        private static GeoPoint? _helmGridCentre;

        // A grid built off the main thread: a new window (`from` null), or `from`'s window again with the samples now known.
        private static void StartGrid(GeoPoint centre, double half, BattleGrid from)
        {
            var samples = new Dictionary<long, float>(HelmOverrides);
            int version = ++_helmVersion;
            _helmBuildStarted = Time.realtimeSinceStartup;
            if (from != null)
            {
                _helmBuild = System.Threading.Tasks.Task.Run(() => from.Rebuild(samples, version));
                return;
            }
            SeabedFiles files = (CampaignSession.Sim as CampaignSim)?.Battles.Seabed;
            NavGrid nav = (CampaignSession.Sim as CampaignSim)?.Nav;
            if (nav == null)
                return;
            // (The seabed's window the battle was planned on, round its point: loaded already, so that the keel watch's read of it on the main
            // thread never waits on a file read here (SeabedFiles' lock). Beyond it (some 300 nm off), the heightmap: Seabed.DepthM's own.)
            GeoPoint point = Plan.Engagement.Point;
            _helmBuild = System.Threading.Tasks.Task.Run(() =>
            {
                Seabed seabed = files?.Around(point);
                Func<GeoPoint, double> depth = seabed != null ? (Func<GeoPoint, double>)seabed.DepthM : p => nav.DepthM(p);
                return BattleGrid.Build(centre, half, depth, samples, version);
            });
        }

        // Where the computer's ships are, for the window and the samples (never the player's: their true places are no business of its).
        private static List<GeoPoint> HelmShips()
        {
            var points = new List<GeoPoint>();
            // ((Allied battle AI, package 2) The enemy's and the allies' (AiRun): the helm steers both, its window holds both.)
            var tags = new HashSet<string>(Plan.Units.Where(u => (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine) && AiRun(u)).Select(u => u.Tag));
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits)
                if (unit != null && !unit.IsDestroyed && !string.IsNullOrEmpty(unit._campaignTag) && tags.Contains(unit._campaignTag))
                    points.Add(PositionOf(unit));
            return points;
        }

        private static GeoPoint PositionOf(ObjectBase unit) => GameGeo.FromGame(unit._geoPosition._latitude, unit._geoPosition._longitude);

        // A slice of the game's terrain read near the computer's ships (HelmSampleNm round each in turn), each pixel once; those whose water
        // differs, for a ship or a boat, from the grid's kept for its next rebuild.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmSample()
        {
            BattleGrid grid = _helmGrid;
            if (HelmSampleCentres.Count == 0)
                return;
            if (HelmSampled.Count > HelmMostSampled)
                HelmSampled.Clear();
            int rows = (int)Math.Ceiling(HelmSampleNm / FineWater.PixelNm), budget = HelmSamplesPerFrame;
            for (int step = 0; step < HelmSampleStepsPerFrame && budget > 0; step++)
            {
                if (_sampleCentre >= HelmSampleCentres.Count)
                    _sampleCentre = 0;
                GeoPoint centre = HelmSampleCentres[_sampleCentre];
                int cols = (int)Math.Ceiling(HelmSampleNm / (FineWater.PixelNm * Math.Max(0.05, Math.Cos(centre.Lat * Math.PI / 180))));
                int side = 2 * cols + 1, cells = side * (2 * rows + 1);
                if (_sampleCell >= cells)
                {
                    _sampleCell = 0;
                    _sampleCentre++;
                    continue;
                }
                int x = Seabed.PixelX(centre.Lon) + _sampleCell % side - cols, y = Seabed.PixelY(centre.Lat) + _sampleCell / side - rows;
                _sampleCell++;
                long key = BattleGrid.Key(x, y);
                if (HelmSampled.Contains(key) || !grid.Local(x, y, out int c, out int r))
                    continue;
                budget--;
                if (!(WaterAt(Seabed.PixelCentre(x, y)) is double water))
                    continue;
                HelmSampled.Add(key);
                int had = grid.Depth(c, r);
                if (BattleGrid.Needs.Any(need => water >= need != had >= need))
                {
                    HelmOverrides[key] = (float)water;
                    _helmDirty++;
                }
            }
        }

        // The searches that are done: each given if it is still its order's and its unit is free (else kept for the next frame).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmLand()
        {
            if (HelmPlans.Count == 0)
                return;
            foreach (HelmPlan plan in HelmPlans.Values.ToList())
            {
                if (plan.Job != null && plan.Job.IsCompleted)
                {
                    Task<HelmRoute[]> job = plan.Job;
                    plan.Job = null;
                    if (job.IsFaulted)
                    {
                        Exception e = job.Exception?.GetBaseException();
                        if (HelmTold.Add("search:" + e?.GetType().Name))
                            Plugin.Log.LogWarning($"{Ai(plan.Unit)}the helm's search for {plan.Name} failed ({e?.Message}); its way as given.");
                        Forget(plan);
                        continue;
                    }
                    plan.Landed = job.Result;
                }
                if (plan.Landed == null)
                    continue;
                // (Not over a way given since by another (a trigger, the game, the commander's course): its unit's last
                // waypoint must still be the way's it was given.)
                if ((object)plan.Unit == null || plan.Unit.IsDestroyed || plan.Unit._playerCommandOverride || plan.Kind != HelmUse.Watched && !StillOurs(plan))
                {
                    Forget(plan);
                    continue;
                }
                if (Free(plan) != null)
                    continue;
                HelmRoute[] landed = plan.Landed;
                plan.Landed = null;
                if (plan.Kind == HelmUse.Watched)
                    Splice(plan, landed);
                else
                {
                    // (Landed while its unit was busy and it has moved on since: from where it is now.)
                    GeoPoint at = PositionOf(plan.Unit);
                    if (landed[0]?.Way != null && GeoPoint.DistanceNm(at, plan.JobFrom) > HelmMovedOnNm)
                        landed[0].Way = FormationHelm.Remaining(landed[0].Way, at);
                    Give(plan, landed[0], "routed");
                }
            }
        }

        // The way its unit sails is still the one the helm gave it (its last waypoint the way's; none left: done).
        private static bool StillOurs(HelmPlan plan)
        {
            if (plan.Applied == null || plan.Applied.Count == 0)
                return false;
            List<GeoPoint> left = NextWaypoints(plan.Unit, int.MaxValue);
            return left != null && left.Count > 0 && GeoPoint.DistanceNm(left[left.Count - 1], plan.Applied[plan.Applied.Count - 1]) <= HelmSameEndNm;
        }

        // Why its unit can't take its way now (null: it can).
        private static string Free(HelmPlan plan) => plan.Kind == HelmUse.Boat ? SubBusy((Submarine)plan.Unit) : Busy(plan.Unit);

        // (ReleaseSubs) Its boats' plans dropped.
        private static void HelmForgetBoats()
        {
            foreach (HelmPlan plan in HelmPlans.Values.Where(p => p.Kind == HelmUse.Boat).ToList())
                Forget(plan);
        }

        private static void Forget(HelmPlan plan)
        {
            if ((object)plan.Unit != null && HelmPlans.TryGetValue(plan.Unit, out HelmPlan had) && ReferenceEquals(had, plan))
                HelmPlans.Remove(plan.Unit);
        }

        // --- Ways --------------------------------------------------------------------------------------------------------------------

        // (Apply, the ships sent home, the submarines) `order`'s way for `unit`: the helm's (see the header), else as before.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmSteer(ObjectBase unit, int groupId, string name, CommandOrder order, List<GeoPoint> way, int telegraph, bool boat, bool sentHome)
        {
            void Before(List<GeoPoint> w)
            {
                if (boat)
                    SetWay(unit, w, telegraph);
                else
                    Steer(unit, w, telegraph);
            }
            BattleGrid grid = _helmGrid;
            HelmAsk ask = null;
            if (HelmOn && grid != null)
                try { ask = FormationHelm.Of(order); } catch (Exception e) { Failed(HelmPart, e); }
            if (ask == null || ask.Kind != HelmKind.Way || way == null || way.Count == 0)
            {
                Before(way);
                HelmPlans.Remove(unit);
                return;
            }
            HelmPlan plan;
            HelmRoute quick;
            GeoPoint from = PositionOf(unit);
            try
            {
                // (A new plan object: a search of the one before still running is never landed, its plan gone from HelmPlans.)
                plan = new HelmPlan
                {
                    Unit = unit, Name = name, GroupId = groupId, Kind = boat ? HelmUse.Boat : sentHome ? HelmUse.SentHome : HelmUse.Leader, Goal = ask.Goal,
                    Telegraph = telegraph, FullR = boat || sentHome ? FormationHelm.LoneNm : FormationHelm.ROf(FormationRadiusNm(unit)),
                };
                HelmPlans[unit] = plan;
                quick = FormationHelm.Plan(grid, from, ask.Goal, plan.FullR, _helmCache, quick: true);
            }
            catch (Exception e)
            {
                Failed(HelmPart, e);
                ReleaseHelm("it failed");
                Before(way);
                return;
            }
            if (quick?.Way?.Count > 0 && !quick.Blocked)
            {
                Give(plan, quick, "planned");
                return;
            }
            // (A search: the way as before meanwhile. None to be had (a point with no clear water near it): that way, the keel watch looking.)
            Before(way);
            plan.Applied = way;
            if (AirOpsCourses.ContainsKey(unit))
                _helmNextAirOps = -1;
            if (quick == null)
                Search(plan, from, ask.Goal);
            else
                Give(plan, quick, "planned");
        }

        // A search for `goal` from `from` off the main thread.
        private static void Search(HelmPlan plan, GeoPoint from, HelmGoal goal)
        {
            BattleGrid grid = _helmGrid;
            HelmCache cache = _helmCache;
            double r = plan.FullR;
            plan.JobFrom = from;
            plan.Landed = null;
            plan.Job = System.Threading.Tasks.Task.Run(() => new[] { FormationHelm.Plan(grid, from, goal, r, cache) });
        }

        // A route given its unit: its way (none, or cut where no way goes on: the one it has kept, the keel watch looking; told once), its
        // formation drawn in for it; logged when it isn't the straight one.
        private static void Give(HelmPlan plan, HelmRoute route, string how)
        {
            if (route?.Way == null || route.Way.Count == 0 || route.Blocked)
            {
                plan.GaveUp = true;
                if (route?.Blocked == true && HelmTold.Add("blocked:" + plan.Name))
                    Plugin.Log.LogInfo($"{Ai(plan.Unit)}{BattleHours() * 60:0} min: the helm found no way for {plan.Name} on the battle's grid at any width; its way as given "
                                       + "(the keel watch looking; not told again).");
                return;
            }
            try
            {
                if (plan.Kind == HelmUse.Boat)
                    SetWay(plan.Unit, route.Way, plan.Telegraph);
                else
                    Steer(plan.Unit, route.Way, plan.Telegraph);
            }
            catch (Exception e)
            {
                if (plan.Kind == HelmUse.Boat)
                {
                    Failed(SubLever, e);
                    ReleaseSubs("its submarines failed");
                }
                else
                {
                    Failed(HelmLever, e);
                    ReleaseSurface("its helm failed");
                }
                return;
            }
            plan.Applied = route.Way;
            // (A carrier steered on air operations turned for its new way at the next look, not in HelmAirOpsSeconds.)
            if (AirOpsCourses.ContainsKey(plan.Unit))
                _helmNextAirOps = -1;
            _helmRoutes++;
            _helmSearches += route.Searches;
            // (Drawn in now only for narrow water within RestoreAheadNm; farther on, at the look that finds it ahead:
            // HelmFormations.)
            if (plan.Kind == HelmUse.Leader && _helmGrid is BattleGrid grid)
                NarrowAhead(grid, plan.Unit, plan.Name, route.Way);
            if (route.Searches > 0 || route.Narrow || route.Moved)
            {
                GeoPoint at = PositionOf(plan.Unit);
                Plugin.Log.LogInfo($"{Ai(plan.Unit)}{BattleHours() * 60:0} min: {plan.Name} {how} on the battle's grid: {route.Way.Count} points, "
                                   + $"{NavGrid.LengthNm(new[] { at }.Concat(route.Way).ToList()):0.0} nm, {route.Nm:0.0#} nm clear round it{(route.Narrow ? $" (its formation's {route.FullNm:0.0#} nm doesn't pass)" : "")}"
                                   + $"{(route.Moved ? ", a point moved off shallows" : "")}"
                                   + $" ({route.Searches} searched, {route.Searched} pixels).");
            }
        }

        // From where it is, its way's points still ahead planned again (its next legs cross shallows, the keel watch saw some ahead).
        private static void Replan(HelmPlan plan, string why)
        {
            if (plan.GaveUp || plan.Applied == null || plan.Applied.Count == 0 || plan.Job != null || MissionTime - plan.LastReplan < HelmReplanSeconds)
                return;
            plan.LastReplan = MissionTime;
            GeoPoint at = PositionOf(plan.Unit);
            // (From its unit's own waypoints, while they are still the way the helm gave (else the plan is retired).)
            if (!StillOurs(plan))
            {
                Forget(plan);
                return;
            }
            List<GeoPoint> left = NextWaypoints(plan.Unit, int.MaxValue);
            if (left == null || left.Count == 0)
                return;
            plan.Goal = HelmGoal.Along(left, -1, plan.Kind == HelmUse.Boat);
            Search(plan, at, plan.Goal);
            // (Told the first HelmReplansTold times a way.)
            if (++plan.Replans <= HelmReplansTold)
                Plugin.Log.LogInfo($"{Ai(plan.Unit)}{BattleHours() * 60:0} min: {plan.Name} planned again from where it is ({why}){(plan.Replans == HelmReplansTold ? "; not told again for this way" : "")}.");
        }

        // The widest station of `leader`'s formation (nm) as the formation had it (before the helm drew it in); 0: none, or not leading one.
        // (Only the stations the helm keeps with the formation (HelmMovable): a decoy picket and the threat-axis
        // stations are placed on the water themselves (HelmReach), a ship acting on its own isn't on its station; none of them asks the
        // formation's way for room.)
        private static double FormationRadiusNm(ObjectBase leader)
        {
            if (!(leader.Formation is UnitFormation formation) || !leader.IsFormationLeader)
                return 0;
            HelmNarrowed.TryGetValue(formation, out HelmNarrowing narrowing);
            double most = 0;
            foreach (SeaPower.Station station in HelmMovable(formation))
            {
                Vector3 v = narrowing != null && narrowing.Originals.TryGetValue(station, out Vector3 was) ? was : station.StationPosition;
                most = Math.Max(most, Math.Sqrt(v.x * v.x + v.z * v.z) / UnityPerNm);
            }
            return most;
        }

        // A formation's stations the helm may draw in: a ship's on it, not the leader's, turning with it (Movable), not acting on its own,
        // not a decoy's picket nor one of the threat-axis stations.
        private static List<SeaPower.Station> HelmMovable(UnitFormation formation)
        {
            var stations = new List<SeaPower.Station>();
            foreach (SeaPower.Station station in formation.Stations.ToList())
            {
                ObjectBase ship = station?.UnitObject;
                if (station == null || station == formation.LeaderStation || ship == null || ship.IsDestroyed || ship.IsAirUnit || station.UnitActsIndependently.Value
                    || !Movable(ship, station) || IsDecoy(ship) || Restations.Values.Any(r => r.Ships.ContainsKey(ship)))
                    continue;
                stations.Add(station);
            }
            return stations;
        }

        // --- Formations drawn in -----------------------------------------------------------------------------------------------------

        // `leader`'s formation drawn in to `radiusNm` (FormationHelm.Narrowed), never wider than it is now: its stations that turn with it,
        // not a convoy's, nor those the threat-axis stations or a decoy hold (theirs are placed on the water: HelmReach), nor one acting on
        // its own. False: nothing drawn in.
        private static bool HelmNarrow(ObjectBase leader, string name, double radiusNm, double fullR, string why)
        {
            if (!(leader.Formation is UnitFormation formation) || !leader.IsFormationLeader || ConvoyOf(formation) != null || !GameFacts.Has(GameFacts.BattleAiHelmPaths))
                return false;
            radiusNm = Math.Max(0, radiusNm);
            if (!HelmNarrowed.TryGetValue(formation, out HelmNarrowing narrowing))
                narrowing = new HelmNarrowing { Leader = leader, Name = name, RadiusNm = double.MaxValue, FullR = fullR };
            if (narrowing.Column || narrowing.RadiusNm <= radiusNm + 0.05)
                return false;
            List<SeaPower.Station> stations = HelmMovable(formation);
            if (stations.Count == 0)
                return false;
            Vector3 OriginalOf(SeaPower.Station s) => narrowing.Originals.TryGetValue(s, out Vector3 v) ? v : s.StationPosition;
            List<(double Right, double Ahead)> drawn = FormationHelm.Narrowed(stations.Select(s => ((double)OriginalOf(s).x / UnityPerNm, (double)OriginalOf(s).z / UnityPerNm)).ToList(),
                                                                             radiusNm, out bool column);
            // (Nothing moved (its stations already fit): nothing recorded, nothing told.)
            var moves = new List<(SeaPower.Station Station, Vector3 To)>();
            for (int i = 0; i < stations.Count; i++)
            {
                Vector3 was = OriginalOf(stations[i]), now = stations[i].StationPosition;
                var to = new Vector3((float)(drawn[i].Right * UnityPerNm), was.y, (float)(drawn[i].Ahead * UnityPerNm));
                if (Math.Abs(to.x - now.x) > 0.01 * UnityPerNm || Math.Abs(to.z - now.z) > 0.01 * UnityPerNm)
                    moves.Add((stations[i], to));
            }
            if (moves.Count == 0)
                return false;
            foreach (SeaPower.Station station in stations)
                if (!narrowing.Originals.ContainsKey(station))
                    narrowing.Originals[station] = station.StationPosition;
            HelmNarrowed[formation] = narrowing;
            foreach (var move in moves)
                formation.ChangeStationPosition(move.Station, move.To);
            narrowing.RadiusNm = radiusNm;
            narrowing.Column = column;
            narrowing.Since = MissionTime;
            _helmNarrowings++;
            Plugin.Log.LogInfo($"{Ai(leader)}{BattleHours() * 60:0} min: {name}'s formation drawn in for {why}: {moves.Count} station(s) "
                               + (column ? $"in a column astern, {FormationHelm.ColumnSpacingNm:0.0} nm apart" : $"within {radiusNm:0.0#} nm of its leader") + "; given back in open water.");
            return true;
        }

        // (`leader`'s formation drawn in before narrow water: the least room along the next RestoreAheadNm of its way
        // (`ahead`: its waypoints; none, straight on; FormationHelm.RoomAhead) less the margin, when that is less than its formation needs
        // (FormationHelm.ROf of its widest station as it had it); drawn in further only by 15% at least a time (no step a look).)
        private static void NarrowAhead(BattleGrid grid, ObjectBase leader, string name, List<GeoPoint> ahead)
        {
            if (!(leader.Formation is UnitFormation formation) || !leader.IsFormationLeader || ConvoyOf(formation) != null)
                return;
            double radius = FormationRadiusNm(leader);
            if (radius < BattleOrders.StationLeastNm)
                return;
            double fullR = FormationHelm.ROf(radius);
            double room = FormationHelm.RoomAhead(grid, PositionOf(leader), ahead, TrueCourseOf(leader), NavGrid.OpenWaterDepthM);
            if (room >= fullR - 1e-6)
                return;
            double target = Math.Max(0, room - FormationHelm.MarginNm);
            if (HelmNarrowed.TryGetValue(formation, out HelmNarrowing had))
            {
                if (target >= had.RadiusNm - 0.05)
                    return;
                target = Math.Min(target, had.RadiusNm * 0.85);
            }
            HelmNarrow(leader, name, target, fullR, $"narrow water ahead ({room:0.0#} nm of room within {FormationHelm.RestoreAheadNm:0} nm)");
        }

        // A formation's stations given back as it had them (those still in it, not now another's to place); logged unless `why` is null.
        private static void RestoreNarrowing(HelmNarrowing narrowing, string why)
        {
            UnitFormation formation = HelmNarrowed.FirstOrDefault(n => ReferenceEquals(n.Value, narrowing)).Key;
            HelmNarrowed.Remove(formation ?? narrowing.Leader?.Formation);
            if (formation == null || formation._isDisbanded)
                return;
            int back = 0;
            foreach (var original in narrowing.Originals)
            {
                ObjectBase ship = original.Key.UnitObject;
                if (ship == null || ship.IsDestroyed || !formation.Stations.Contains(original.Key) || Leads(ship, original.Key) || original.Key.UnitActsIndependently.Value
                    || IsDecoy(ship) || Restations.Values.Any(r => r.Ships.ContainsKey(ship)))
                    continue;
                formation.ChangeStationPosition(original.Key, original.Value);
                back++;
            }
            if (why != null)
                Plugin.Log.LogInfo($"{Ai(narrowing.Leader)}{BattleHours() * 60:0} min: {narrowing.Name}'s formation given back its stations ({why}): {back} ship(s).");
        }

        // (Package H's stations, E's decoy, taking a ship's station) The station as its formation had it before the helm drew it in, the
        // helm letting go of it (null: not drawn in).
        private static Vector3? HelmTakeOriginal(UnitFormation formation, SeaPower.Station station)
        {
            if (formation == null || !HelmNarrowed.TryGetValue(formation, out HelmNarrowing narrowing) || !narrowing.Originals.TryGetValue(station, out Vector3 was))
                return null;
            narrowing.Originals.Remove(station);
            return was;
        }

        // How far out on `trueBearing` from `leader` a station may be, `nm` at most: short of shallows by the margin, the least station's at
        // least (FormationHelm.RayNm); `nm` itself without the helm.
        private static double HelmReach(ObjectBase leader, double trueBearing, double nm)
        {
            BattleGrid grid = _helmGrid;
            if (!HelmOn || grid == null || (object)leader == null)
                return nm;
            try
            {
                double clear = FormationHelm.RayNm(grid, PositionOf(leader), trueBearing, nm, NavGrid.OpenWaterDepthM);
                return clear >= nm - 1e-6 ? nm : Math.Max(BattleOrders.StationLeastNm, clear - FormationHelm.MarginNm);
            }
            catch (Exception e)
            {
                Failed(HelmPart, e);
                return nm;
            }
        }

        // --- Courses -----------------------------------------------------------------------------------------------------------------

        // A course for `leader` looked along AheadNm at its speed: itself when clear (or without the helm), else the nearest clear one within
        // `maxOffDeg` (its formation's width first, then a lone ship's); null: none.
        private static double? HelmCourse(ObjectBase leader, double course, double maxOffDeg)
        {
            BattleGrid grid = _helmGrid;
            if (!HelmOn || grid == null)
                return course;
            try
            {
                GeoPoint at = PositionOf(leader);
                double ahead = FormationHelm.AheadNm(Math.Max(leader._velocityInKnots, 10));
                if (FormationHelm.BlockedNm(grid, at, course, ahead, NavGrid.OpenWaterDepthM, FormationHelm.LoneNm) == null)
                    return course;
                return FormationHelm.ClearCourse(grid, at, course, ahead, NavGrid.OpenWaterDepthM, FormationHelm.ROf(FormationRadiusNm(leader)), maxOffDeg);
            }
            catch (Exception e)
            {
                Failed(HelmPart, e);
                return course;
            }
        }

        // (Apply: a course order) Its course looked along ±90°: the clear one nearest it (none: its own, the keel watch the last resort);
        // a way the helm was giving it forgotten.
        private static double HelmCourseOrder(ObjectBase leader, string name, double course)
        {
            HelmPlans.Remove(leader);
            double held = HelmCourse(leader, course, 90) ?? course;
            if (Math.Abs(held - course) > 0.5)
                Plugin.Log.LogInfo($"{Ai(leader)}{BattleHours() * 60:0} min: {name}'s course {course:000} runs into shallows on the battle's grid: {held:000} held instead.");
            return held;
        }

        // (Apply's course order, Defend) A course of the commander's set off the one it asked for (turned off
        // shallows as it was given): the asked one kept for HelmCourses to go back to once it is clear.
        private static void HelmAsked(SetCourse held, double asked)
        {
            if (Math.Abs(Mathf.DeltaAngle(held.Course.Value, (float)asked)) > 0.5)
                HelmIntended[held] = asked;
        }

        // Each look: the courses the commander holds (its course orders, its defensive turns) looked along again from the course it asked
        // for (HelmIntended: a course turned off shallows goes back to it once that is clear); one heading into shallows turned onto the
        // clear one nearest it (±90°, a defensive one ±30°), a defensive one with none let go (back on its way).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmCourses(BattleGrid grid)
        {
            foreach (SetCourse gone in HelmIntended.Keys.Where(s => !CommanderCourses.Values.Contains(s)).ToList())
                HelmIntended.Remove(gone);
            foreach (var held in CommanderCourses.ToList())
            {
                ObjectBase leader = held.Key;
                if ((object)leader == null || leader.IsDestroyed || !ReferenceEquals(leader.CourseCommand.Value, held.Value))
                    continue;
                bool defensive = DefendHeld.TryGetValue(leader, out SetCourse d) && ReferenceEquals(d, held.Value);
                double course = held.Value.Course.Value;
                double intended = HelmIntended.TryGetValue(held.Value, out double asked) ? asked : course;
                double? clear = HelmCourse(leader, intended, defensive ? 30 : 90);
                if (clear is double c && Math.Abs(Mathf.DeltaAngle((float)c, (float)course)) < 0.5)
                    continue;
                if (clear is double back && Math.Abs(Mathf.DeltaAngle((float)back, (float)intended)) < 0.5)
                {
                    // (Its own course clear again: back on it.)
                    held.Value.Course.Value = (float)intended;
                    HelmIntended.Remove(held.Value);
                    continue;
                }
                if (!HelmIntended.ContainsKey(held.Value))
                    HelmIntended[held.Value] = intended;
                string name = Plan.Units.FirstOrDefault(u => u.Tag == leader._campaignTag)?.GroupName ?? leader._campaignTag;
                bool tell = !HelmCourseTold.TryGetValue(leader, out float told) || MissionTime - told > 120;
                if (clear is double turned)
                {
                    held.Value.Course.Value = (float)turned;
                    if (tell)
                        Plugin.Log.LogInfo($"{Ai(leader)}{BattleHours() * 60:0} min: {name}'s {(defensive ? "defensive " : "")}course {intended:000} runs into shallows: {turned:000} held instead.");
                }
                else if (defensive)
                {
                    LetGoOfCourse(leader);
                    if (tell)
                        Plugin.Log.LogInfo($"{Ai(leader)}{BattleHours() * 60:0} min: {name}'s defensive course {intended:000} runs into shallows, none clear near it: let go, back on its way.");
                }
                else
                    continue;
                if (tell)
                    HelmCourseTold[leader] = MissionTime;
            }
        }

        // --- Each look (the Watcher's half second; the battle's clock) ---------------------------------------------------------------
        public static void HelmLook()
        {
            _helmMission = Plan != null && IsOurMission;
            if (Plan == null || !_loadDone || HasFailed(HelmPart) || !HelmOn || _helmGrid == null)
                return;
            try
            {
                BattleGrid grid = _helmGrid;
                // (The carriers steered held on their next waypoint at every look, not every HelmAirOpsSeconds:
                // none passes its waypoint between two.)
                HelmAirOpsHold();
                if (MissionTime >= _helmNextAirOps)
                {
                    _helmNextAirOps = MissionTime + HelmAirOpsSeconds;
                    HelmAirOps();
                }
                if (MissionTime >= _helmNextLook)
                {
                    _helmNextLook = MissionTime + HelmLookSeconds;
                    HelmSampleCentres.Clear();
                    HelmSampleCentres.AddRange(HelmShips().Take(32));
                    HelmPlansLook(grid);
                    HelmCourses(grid);
                    HelmFormations(grid);
                }
                if (MissionTime >= _helmNextWatch)
                {
                    _helmNextWatch = MissionTime + HelmWatchSeconds;
                    HelmWatch(grid);
                }
                if (_startTime >= 0 && MissionTime >= _helmNextTrace)
                {
                    _helmNextTrace = MissionTime + HelmTraceMinutes * 60;
                    HelmTrace(grid);
                }
            }
            catch (Exception e)
            {
                Failed(HelmPart, e);
                ReleaseHelm("it failed");
            }
        }

        // The ways it gave: their leaders gone or no longer leading (the way to the group's new leader), out of the player's hands; their
        // next legs looked along on the grid (new samples): crossing shallows, planned again; near the window's edge, a new window.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmPlansLook(BattleGrid grid)
        {
            foreach (HelmPlan plan in HelmPlans.Values.ToList())
            {
                if (plan.Kind == HelmUse.Watched)
                    continue;
                ObjectBase unit = plan.Unit;
                if ((object)unit == null || unit.IsDestroyed || unit.Formation != null && !unit.IsFormationLeader && plan.Kind == HelmUse.Leader)
                {
                    NewLeader(plan);
                    continue;
                }
                if (unit._playerCommandOverride)
                {
                    Forget(plan);
                    continue;
                }
                if (plan.Job != null || plan.Landed != null || plan.Applied == null)
                    continue;
                // (Retired once its way is done or another has given its unit a way (a trigger, the game).)
                if (!StillOurs(plan))
                {
                    Forget(plan);
                    continue;
                }
                GeoPoint at = PositionOf(unit);
                // (A formation's leader only: a lone ship's or a boat's way beyond the window is the seabed's as before.
                // (Never for one gone far from the battle (MostHalfNm beyond its point), whose pull would take the window off the fight.))
                if (plan.Kind == HelmUse.Leader && !grid.Covers(at, HelmSlideEdgeNm) && GeoPoint.DistanceNm(at, Plan.Engagement.Point) <= 2 * BattleGrid.MostHalfNm)
                    Slide(at);
                List<GeoPoint> next = NextWaypoints(unit, FormationHelm.WatchedLegs);
                if (next == null || next.Count == 0)
                    continue;
                if (FormationHelm.CrossesShallows(grid, at, next, plan.Goal.Need) >= 0 && Free(plan) == null)
                    Replan(plan, "its next legs cross shallows on the battle's grid");
            }
        }

        // A commanded group's leader gone (sunk, out of its formation): its way given to the ship that leads it now, from where that is.
        private static void NewLeader(HelmPlan plan)
        {
            Forget(plan);
            // ((Package L2) Never for a scattered convoy: its merchants on their own flee ways.)
            if (plan.Kind != HelmUse.Leader || plan.GroupId < 0 || plan.Applied == null || ScatteredConvoys.Contains(plan.GroupId))
                return;
            Dictionary<string, ObjectBase> alive = AliveByTag();
            ObjectBase leader = Plan.Units.Where(u => u.GroupId == plan.GroupId && u.Kind == BattleUnitKind.Ship && alive.ContainsKey(u.Tag)).Select(u => alive[u.Tag])
                .Where(s => !ReferenceEquals(s, plan.Unit) && !DetachedObjects.Contains(s)).FirstOrDefault(s => s.Formation == null || s.IsFormationLeader);
            // (Nor one the commander has given a course (its order of this look stands).)
            if ((object)leader == null || ReferenceEquals(leader, plan.Unit) || leader._playerCommandOverride || HelmPlans.ContainsKey(leader) || Busy(leader) != null
                || CommanderCourses.ContainsKey(leader) || leader.CourseCommand.Value != null)
                return;
            List<GeoPoint> left = FormationHelm.Remaining(plan.Applied, PositionOf(leader));
            if (left.Count == 0)
                return;
            var next = new HelmPlan
            {
                Unit = leader, Name = plan.Name, GroupId = plan.GroupId, Kind = HelmUse.Leader, Goal = HelmGoal.Along(left, -1), Telegraph = plan.Telegraph,
                FullR = FormationHelm.ROf(FormationRadiusNm(leader)), Applied = left,
            };
            HelmPlans[leader] = next;
            Steer(leader, left, plan.Telegraph);
            Search(next, PositionOf(leader), next.Goal);
            Plugin.Log.LogInfo($"{Ai(plan.Unit)}{BattleHours() * 60:0} min: {plan.Name}: {(plan.Unit == null || plan.Unit.IsDestroyed ? "its leader is gone" : "its leader no longer leads it")}; "
                               + $"{Plan.Units.FirstOrDefault(u => u.Tag == leader._campaignTag)?.Hull?.Name ?? leader._campaignTag} takes its way ({left.Count} points), planned again.");
        }

        // A new window round the battle's ships, `at` well inside it (HelmSlideSeconds apart).
        private static void Slide(GeoPoint at)
        {
            if (_helmBuild != null || Time.unscaledTime < _helmSlideAt)
                return;
            _helmSlideAt = Time.unscaledTime + HelmSlideSeconds;
            List<GeoPoint> ships = HelmShips();
            ships.Add(at);
            var (centre, half) = BattleGrid.WindowFor(ships);
            if (GeoPoint.DistanceNm(centre, at) > half - 2 * HelmSlideEdgeNm)
                centre = GeoPoint.Offset(at, GeoPoint.BearingDeg(at, centre), Math.Max(0, half - 2 * HelmSlideEdgeNm));
            StartGrid(centre, half, null);
        }

        // A unit's next waypoints (its tasks all GoToWaypointTask), `most` of them; null: it doesn't sail by waypoints.
        private static List<GeoPoint> NextWaypoints(ObjectBase unit, int most)
        {
            if ((object)unit._userRoot == null)
                return null;
            var tasks = unit._userRoot.TaskViewModels;
            if (tasks.Count == 0 || !tasks.All(t => (object)t?.Task is GoToWaypointTask))
                return null;
            var points = new List<GeoPoint>();
            for (int i = 0; i < tasks.Count && i < most; i++)
            {
                GeoPosition p = tasks[i].Task.WaypointPosition;
                points.Add(GameGeo.FromGame(p._latitude, p._longitude));
            }
            return points;
        }

        // (Each look, every computer formation's leader looked along the next RestoreAheadNm of its way: less room there
        // than its formation needs, drawn in to it before it gets there (NarrowAhead). The formations drawn in given back once the water
        // ahead of their leader is open again for their own width (FormationHelm.OpenAgain), HelmNarrowHoldSeconds after the last drawing
        // in at least.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmFormations(BattleGrid grid)
        {
            Dictionary<string, ObjectBase> alive = AliveByTag();
            foreach (BattleUnit planned in Plan.Units.Where(u => AiRun(u) && u.Kind == BattleUnitKind.Ship))
                if (alive.TryGetValue(planned.Tag, out ObjectBase leader) && leader.Formation != null && leader.IsFormationLeader && !leader._playerCommandOverride
                    && grid.Covers(PositionOf(leader), 0))
                    NarrowAhead(grid, leader, planned.GroupName, NextWaypoints(leader, FormationHelm.WatchedLegs));
            foreach (var entry in HelmNarrowed.ToList())
            {
                HelmNarrowing narrowing = entry.Value;
                ObjectBase leader = entry.Key.LeaderStation?.UnitObject;
                if (entry.Key._isDisbanded || (object)leader == null || leader.IsDestroyed)
                {
                    // (Its stations given back all the same: a ship promoted later would lead them drawn in for good.)
                    RestoreNarrowing(narrowing, "its leader is gone");
                    HelmNarrowed.Remove(entry.Key);
                    continue;
                }
                GeoPoint at = PositionOf(leader);
                List<GeoPoint> ahead = NextWaypoints(leader, FormationHelm.WatchedLegs) ?? new List<GeoPoint> { GeoPoint.Offset(at, TrueCourseOf(leader), FormationHelm.RestoreAheadNm) };
                if (MissionTime - narrowing.Since >= HelmNarrowHoldSeconds && FormationHelm.OpenAgain(grid, at, ahead, NavGrid.OpenWaterDepthM, narrowing.FullR))
                    RestoreNarrowing(narrowing, "open water again");
            }
        }

        // --- The keel watch's last resort --------------------------------------------------------------------------------------------

        // (Keel) `unit` heading into shallows (`turn`): the helm's instead, unless they are within KeelImminentNm or under it: a wingman of a
        // computer leader has its formation drawn in to the room its station has on its bearing; a leader the helm steers is planned again
        // from where it is; a leader sailing its mission's way has its next legs planned (HelmWatchOne). True: the helm took it.
        private static bool HelmTakesKeel(ObjectBase unit, BattleUnit planned, GeoPoint at, KeelTurn turn, bool byWaypoints, Func<GeoPoint, double> water)
        {
            BattleGrid grid = _helmGrid;
            if (!HelmOn || grid == null || water(at) < NavGrid.OpenWaterDepthM || GeoPoint.DistanceNm(at, turn.Shallow) <= KeelImminentNm)
                return false;
            try
            {
                if (!byWaypoints && unit.FollowingFormation && unit.IsFormationWingman && unit.Formation is UnitFormation formation
                    && formation.LeaderStation?.UnitObject is ObjectBase leader && !leader.IsDestroyed && !ReferenceEquals(leader, unit)
                    && formation.GetStationForUnit(unit) is SeaPower.Station station)
                {
                    // (Only a station the helm may draw in itself (as HelmNarrow's): else the keel watch turns the ship.)
                    if (station.UnitActsIndependently.Value || !Movable(unit, station) || IsDecoy(unit) || Restations.Values.Any(r => r.Ships.ContainsKey(unit))
                        || ConvoyOf(formation) != null)
                        return false;
                    Vector3 v = station.StationPosition;
                    double out_ = Math.Sqrt(v.x * v.x + v.z * v.z) / UnityPerNm;
                    if (out_ < BattleOrders.StationLeastNm)
                        return false;
                    double bearing = TrueCourse(leader.transform.eulerAngles.y + Math.Atan2(v.x, v.z) * 180 / Math.PI, leader._geoPosition);   // (the station's offset is in the game's grid)
                    double reach = FormationHelm.RayNm(grid, PositionOf(leader), bearing, out_, NavGrid.OpenWaterDepthM);
                    double radius = FormationRadiusNm(leader) * Math.Max(0, reach - FormationHelm.MarginNm) / out_;
                    string group = planned?.GroupName ?? leader._campaignTag;
                    return HelmNarrow(leader, group, Math.Min(radius, (HelmNarrowed.TryGetValue(formation, out HelmNarrowing n) ? n.RadiusNm : FormationRadiusNm(leader)) * 0.7),
                                      FormationHelm.ROf(FormationRadiusNm(leader)), $"{planned?.Hull?.Name ?? unit._campaignTag}'s station over shallows");
                }
                if (!byWaypoints)
                    return false;
                if (HelmPlans.TryGetValue(unit, out HelmPlan plan))
                {
                    if (plan.Kind == HelmUse.Watched || plan.Job != null)
                        return plan.Job != null;
                    if (MissionTime - plan.LastReplan < HelmReplanSeconds)
                        return false;
                    Replan(plan, $"the keel watch saw shallows {GeoPoint.DistanceNm(at, turn.Shallow):0.0} nm ahead");
                    return plan.Job != null;
                }
                return HelmWatchOne(grid, unit, planned, at);
            }
            catch (Exception e)
            {
                Failed(HelmPart, e);
                ReleaseHelm("it failed");
                return false;
            }
        }

        // --- The leaders it doesn't command ------------------------------------------------------------------------------------------

        // Every HelmWatchSeconds: the computer's leaders it doesn't steer, sailing by their mission's waypoints (HelmWatchOne).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmWatch(BattleGrid grid)
        {
            Dictionary<string, BattleUnit> ships = Plan.Units.Where(u => AiRun(u) && u.Kind == BattleUnitKind.Ship).GroupBy(u => u.Tag).ToDictionary(g => g.Key, g => g.First());
            foreach (ObjectBase unit in Singleton<ObjectsManager>.Instance._listOfAllUnits.ToList())
            {
                if (unit == null || unit.IsDestroyed || string.IsNullOrEmpty(unit._campaignTag) || !ships.TryGetValue(unit._campaignTag, out BattleUnit planned)
                    || unit.Formation != null && !unit.IsFormationLeader || HelmPlans.ContainsKey(unit))
                    continue;
                HelmWatchOne(grid, unit, planned, PositionOf(unit));
            }
            foreach (ObjectBase gone in HelmWatchTried.Keys.Where(u => (object)u == null || u.IsDestroyed).ToList())
                HelmWatchTried.Remove(gone);
        }

        // One leader sailing its mission's way: its next WatchedLegs legs looked along on the grid for a lone ship; the first that crosses
        // shallows and those before it planned for its formation's width off the main thread, then spliced into its waypoints (Splice).
        // Once a way (its waypoints the same). True: planned.
        private static bool HelmWatchOne(BattleGrid grid, ObjectBase unit, BattleUnit planned, GeoPoint at)
        {
            if (unit._playerCommandOverride || Busy(unit) != null || HelmPlans.ContainsKey(unit))
                return false;
            List<GeoPoint> next = NextWaypoints(unit, FormationHelm.WatchedLegs);
            if (next == null || next.Count == 0)
                return false;
            string mark = $"{unit._userRoot.TaskViewModels.Count}:{next[0]}";
            if (HelmWatchTried.TryGetValue(unit, out string tried) && tried == mark)
                return false;
            int leg = FormationHelm.CrossesShallows(grid, at, next);
            if (leg < 0)
                return false;
            HelmWatchTried[unit] = mark;
            List<WaypointData> kept = unit.ExportWaypoints();
            if (kept.Count != unit._userRoot.TaskViewModels.Count || kept.Count <= leg)
                return false;
            double r = FormationHelm.ROf(FormationRadiusNm(unit));
            var plan = new HelmPlan
            {
                Unit = unit, Name = $"{planned?.Hull?.Name ?? unit._campaignTag} ({planned?.GroupName}, its mission's way)", GroupId = planned?.GroupId ?? -1,
                Kind = HelmUse.Watched, FullR = r, Kept = kept, Legs = leg + 1, JobFrom = at,
            };
            HelmPlans[unit] = plan;
            var legs = new List<(GeoPoint, GeoPoint)>();
            GeoPoint a = at;
            for (int i = 0; i <= leg; i++)
            {
                legs.Add((a, next[i]));
                a = next[i];
            }
            HelmCache cache = _helmCache;
            plan.Job = System.Threading.Tasks.Task.Run(() => legs.Select(l => FormationHelm.Plan(grid, l.Item1, HelmGoal.To(l.Item2), r, cache)).ToArray());
            return true;
        }

        // A watched leader's legs planned: its waypoints given again with the routed points before each leg's own (named HelmPoint, its
        // telegraph), a point moved off shallows moved, the mission's own after them as they were (ImportWaypoints: speeds, a loop); only
        // while its waypoints are still those it had.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Splice(HelmPlan plan, HelmRoute[] routes)
        {
            Forget(plan);
            ObjectBase unit = plan.Unit;
            List<GeoPoint> next = NextWaypoints(unit, 1);
            List<WaypointData> kept = plan.Kept;
            if (next == null || next.Count == 0 || unit._userRoot.TaskViewModels.Count != kept.Count
                || GeoPoint.DistanceNm(next[0], GameGeo.FromGame(kept[0]._geoposition._latitude, kept[0]._geoposition._longitude)) > 0.05)
                return;
            var combined = new List<WaypointData>();
            int added = 0;
            for (int j = 0; j < kept.Count; j++)
            {
                if (j < plan.Legs && j < routes.Length && routes[j]?.Way?.Count > 0 && !routes[j].Blocked)
                {
                    List<GeoPoint> way = routes[j].Way;
                    for (int k = 0; k < way.Count - 1; k++)
                    {
                        combined.Add(new WaypointData
                        {
                            _geoposition = GameGeo.Position(way[k]), _allowFormationManeuver = combined.Count > 0, wpName = HelmPoint, _setTelegraph = kept[j]._setTelegraph,
                        });
                        added++;
                    }
                    GeoPosition own = kept[j]._geoposition;
                    if (GeoPoint.DistanceNm(way[way.Count - 1], GameGeo.FromGame(own._latitude, own._longitude)) > 0.05)
                    {
                        GeoPosition moved = GameGeo.Position(way[way.Count - 1]);
                        moved._height = own._height;
                        kept[j]._geoposition = moved;
                    }
                }
                combined.Add(kept[j]);
            }
            if (added == 0 && !routes.Any(r => r?.Moved == true))
                return;
            unit.RemoveWaypoints();
            unit.ImportWaypoints(combined);
            _helmSplices++;
            Plugin.Log.LogInfo($"{Ai(plan.Unit)}{BattleHours() * 60:0} min: {plan.Name}: {plan.Legs} leg(s) of it crossing shallows planned on the battle's grid, "
                               + $"{added} point(s) added at {routes.Where(r => r?.Way != null).Select(r => r.Nm).DefaultIfEmpty(plan.FullR).Min():0.0#} nm clear; its mission's waypoints kept.");
            HelmWatchTried[unit] = $"{unit._userRoot.TaskViewModels.Count}:{NextWaypoints(unit, 1)?.FirstOrDefault()}";
        }

        // (TriggerFired) A trigger's way from where its unit is: planned on the grid when every leg is straight or known; else as it is, and
        // the helm's watch looks at its legs at once (HelmWatchOne, off the main thread).
        private static List<GeoPoint> HelmTriggerWay(ObjectBase unit, GeoPoint now, List<GeoPoint> way)
        {
            BattleGrid grid = _helmGrid;
            if (!HelmOn || grid == null || way == null || way.Count == 0)
                return way;
            try
            {
                HelmRoute quick = FormationHelm.Plan(grid, now, HelmGoal.Along(way, -1), FormationHelm.ROf(FormationRadiusNm(unit)), _helmCache, quick: true);
                // (Never a way cut short where a point of it has no clear water near it (a port, a bay).)
                if (quick?.Way?.Count > 0 && !quick.Blocked)
                    return quick.Way;
                HelmWatchTried.Remove(unit);
                _helmNextWatch = -1;
                return way;
            }
            catch (Exception e)
            {
                Failed(HelmPart, e);
                return way;
            }
        }

        // --- Carriers on air operations ----------------------------------------------------------------------------------------------

        // Every HelmAirOpsSeconds: each computer carrier leading by waypoints in the game's PerformingAirOps steered along its way (see the
        // header): a course of ours set (none held, or the state's own heading hold) or turned for its next waypoint; ours let go once the
        // state is over or another course has replaced it.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmAirOps()
        {
            foreach (var held in AirOpsCourses.ToList())
            {
                ObjectBase ship = held.Key;
                bool ours = (object)ship != null && !ship.IsDestroyed && ReferenceEquals(ship.CourseCommand.Value, held.Value);
                // (Kept only while it is in the state, still leads and still has its way.)
                if (ours && ship.StateMachine?.CurrentState is global::VesselStates.PerformingAirOps && (ship.Formation == null || ship.IsFormationLeader)
                    && NextWaypoints(ship, 1)?.Count > 0)
                    continue;
                if (ours)
                    ship.CourseCommand.Value = null;
                AirOpsCourses.Remove(held.Key);
            }
            Dictionary<string, ObjectBase> alive = AliveByTag();
            // ((Allied battle AI, package 2) The ships the computer steers (AiRun): the enemy's and the allies', never the player's own.)
            foreach (BattleUnit planned in Plan.Units.Where(u => AiRun(u) && u.Kind == BattleUnitKind.Ship))
            {
                if (!alive.TryGetValue(planned.Tag, out ObjectBase ship) || !ship._performingAirOps || !(ship.StateMachine?.CurrentState is global::VesselStates.PerformingAirOps)
                    || ship._playerCommandOverride || ship.Formation != null && !ship.IsFormationLeader || KeelHolds.ContainsKey(planned.Tag) || Evasions.ContainsKey(ship))
                    continue;
                List<GeoPoint> next = NextWaypoints(ship, 1);
                if (next == null || next.Count == 0)
                    continue;
                GeoPoint at = PositionOf(ship);
                // (Always its next waypoint: the game ends one only within its own tolerance (GoToWaypointTask.OnUpdate),
                // so aiming past it early could leave it circling.)
                GeoPoint to = next[0];
                if (!(AirOpsCourseTo(ship, at, to) is float course))
                    continue;
                ICourseCommand now = ship.CourseCommand.Value;
                if (AirOpsCourses.TryGetValue(ship, out SetCourse mine))
                {
                    mine.Course.Value = course;
                    continue;
                }
                // (Not over a course of another's: the commander's, a defensive turn's, the keel watch's, a convoy turn's.)
                if (now != null && (!(now is SetCourse set) || CommanderCourses.Values.Contains(set) || DefendHeld.Values.Contains(set) || KeelHolds.Values.Any(k => ReferenceEquals(k.Course, set))))
                    continue;
                var steer = new TrueCourseHold(course);
                ship.CourseCommand.Value = steer;
                AirOpsCourses[ship] = steer;
                if (HelmTold.Add("airops:" + planned.Tag))
                    Plugin.Log.LogInfo($"{Ai(planned)}{BattleHours() * 60:0} min: {planned.Hull?.Name ?? planned.Tag} ({planned.GroupName}) on air operations holds its heading "
                                       + $"(the game's PerformingAirOps steers by a held course, not its waypoints): steered along its way, {course:000} for its next waypoint "
                                       + $"{GeoPoint.DistanceNm(at, to):0.0} nm off (each time, not logged again).");
            }
        }

        // (The course for `to` from `at`; null: the game ends the waypoint now (the game's code, 0.8.6:
        // GoToWaypointTask.OnUpdate finishes it within its Tolerance, ObjectBase.WaypointTolerance, the ship's _waypointTolerance in Unity
        // units, while not Aligning), the course kept as it is.)
        private static float? AirOpsCourseTo(ObjectBase ship, GeoPoint at, GeoPoint to)
        {
            double arrive = Math.Max(0.001, ship.WaypointTolerance / UnityPerNm);
            return GeoPoint.DistanceNm(at, to) <= arrive ? (float?)null : (float)GeoPoint.BearingDeg(at, to);
        }

        // Each look: the carriers already steered on air operations turned for their next waypoint (the rest of HelmAirOps keeps its pace).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmAirOpsHold()
        {
            foreach (var held in AirOpsCourses)
            {
                ObjectBase ship = held.Key;
                if ((object)ship == null || ship.IsDestroyed || !ReferenceEquals(ship.CourseCommand.Value, held.Value) || !(NextWaypoints(ship, 1) is List<GeoPoint> next) || next.Count == 0)
                    continue;
                if (AirOpsCourseTo(ship, PositionOf(ship), next[0]) is float course)
                    held.Value.Course.Value = course;
            }
        }

        // --- The trace ---------------------------------------------------------------------------------------------------------------

        // Every HelmTraceMinutes: each computer group's leader, who it is, its state, heading, next waypoint and how far, the course it holds,
        // whether the commander drives it or the helm watches it, on air operations; the grid's version and its terrain samples.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void HelmTrace(BattleGrid grid)
        {
            ICollection<int> commanded = CommandedNow;
            Dictionary<string, ObjectBase> alive = AliveByTag();
            var lines = new List<string>();
            foreach (var group in Plan.Units.Where(u => AiRun(u) && u.Kind == BattleUnitKind.Ship).GroupBy(u => u.GroupId))
            {
                ObjectBase leader = group.Where(u => alive.ContainsKey(u.Tag)).Select(u => alive[u.Tag]).FirstOrDefault(s => s.Formation == null || s.IsFormationLeader);
                if ((object)leader == null)
                    continue;
                BattleUnit planned = group.First(u => u.Tag == leader._campaignTag);
                GeoPoint at = PositionOf(leader);
                List<GeoPoint> next = NextWaypoints(leader, 1);
                string way = next?.Count > 0 ? $"next waypoint {next[0]} {GeoPoint.DistanceNm(at, next[0]):0.0} nm off ({leader._userRoot.TaskViewModels.Count} left)"
                    : (object)leader._userRoot != null && leader._userRoot.TaskViewModels.Count > 0 ? $"{leader._userRoot.TaskViewModels.Count} tasks, not waypoints" : "no waypoints";
                string course = leader.CourseCommand.Value is ICourseCommand held
                    ? $", course {TrueCourse(held.GetDemandedCourse(leader), leader._geoPosition):000} held ({(AirOpsCourses.TryGetValue(leader, out SetCourse a) && ReferenceEquals(a, held) ? "the helm's on air operations" : CommanderCourses.Values.Contains(held as SetCourse) ? "the commander's" : KeelHolds.ContainsKey(leader._campaignTag) ? "the keel watch's" : "the game's")})"
                    : "";
                lines.Add($"{planned.GroupName}{(planned.Allied ? " (allied)" : "")}: {planned.Hull?.Name ?? planned.Tag} ({planned.Tag}) leads, {leader.StateMachine?.CurrentState?.GetType().Name ?? "no state"}, "
                          + $"heading {leader.transform.eulerAngles.y:000} at {leader._velocityInKnots:0} kn, {way}{course}; "
                          + $"{(commanded != null && commanded.Contains(group.Key) ? "commanded" : "its mission's")}{(HelmPlans.ContainsKey(leader) ? ", the helm's way" : "")}"
                          + $"{(leader._performingAirOps ? ", on air operations" : "")}{(leader.Formation != null && HelmNarrowed.ContainsKey(leader.Formation) ? ", drawn in" : "")}");
            }
            Plugin.Log.LogInfo($"Battle AI: {BattleHours() * 60:0} min: helm trace (grid v{grid.Version}, {HelmOverrides.Count} terrain samples over its seabed, "
                               + $"{_helmRoutes} ways routed, {_helmSearches} searches, {_helmSplices} mission ways spliced, {_helmNarrowings} formations drawn in): "
                               + (lines.Count == 0 ? "no computer leader afloat." : string.Join(" | ", lines)));
        }

        // --- Decks -------------------------------------------------------------------------------------------------------------------

        // (ReadDecks) A deck that was planned and no longer is: why, logged once a deck.
        private static void DeckUnplanned(ObjectBase unit, string name, bool working, double minutes)
        {
            if (!DeckUnplannedTold.Add(unit._campaignTag ?? name))
                return;
            bool sinking = (unit as Vessel)?._compartments?._isSinking == true;
            string why = sinking ? "it is sinking" : !working ? "its deck is out of action"
                : unit._obp?._flightDeck?._aiDisabled == true ? "its deck's AI is off"
                : unit._ai == null ? "it has no AI"
                : unit.Formation != null && !unit.IsFormationLeader ? "it no longer leads its formation (a CVS runs its air operations only as its formation's leader)"
                : "its deck no longer runs air operations";
            Plugin.Log.LogInfo($"{Ai(unit)}{minutes:0} min: {name}'s deck no longer planned: {why}.");
        }
    }
}
