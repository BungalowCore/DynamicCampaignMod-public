using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using HarmonyLib;
using MapControl;
using Noesis;

namespace DynamicCampaignMod.UI.Map
{
    // ((F16) What a drag of the campaign map costs, in the log (the developer tools: a Debug build): once a second
    // while the map moves, one Info line ("Map perf ..."): the frames and their time, the view's changes (every handler the map calls on a
    // pan or zoom), the map panels' layout, our lines on the game's renderer, and each part of the campaign's own frame and refresh (Add, from CampaignDriver and CampaignUI), in ms per frame (a refresh: ms each). Nothing is
    // logged while the map stands still, nor outside the campaign map (Active), (unless a frame in the second took
    // over SlowFrameMs: then the line comes anyway, "0 of n frames moving", at most once every 10 s and never while fast-forwarding). ((L62) Also timed, by the same patches: Noesis' views' whole
    // frame (NoesisView.UpdateInternal; less its stats' update, the managed side), the input (NoesisView.OnGUI, with the map's hit tests in
    // it: InteractionStateBroker.HandledEvent) and the game's Scheduler.Update.) Not timed: the game itself.
    // Noesis' paths tessellated are its stats' running total taken frame to frame (the total starts again with a new view).
    internal static class MapPerf
    {
        private const float WindowSeconds = 1;
        // (A frame this slow logs its second even with the map standing still.)
        private const double SlowFrameMs = 33;
        // At most once in this many seconds while the map stands still (the next time allowed).
        private const float StillLogSeconds = 10;
        private static float _nextStillLog;
        // ((Globe map, step 1) The globe's idle cost: a still second logged every this many seconds too (its frame times), whether
        // slow or not; and its centre as last seen, since on the globe a pan turns the globe about its centre (the projection's centre moves)
        // and may leave the view matrix as it was.)
        private const float IdleLogSeconds = 5;
        private const double CentreMovedDegrees = 1e-7;
        private static float _nextIdleLog;
        private static double _lastLat = double.NaN, _lastLon = double.NaN;

        // (The map's group symbols placed in the second (the game's GroupLocation setter, each a route line remade),
        // and how many are drawn: Game/Mirror/MapMirror.)
        public static int GroupsPlaced, GroupsDrawn;
        // (L62) Noesis' running total of paths tessellated at the last frame, and the garbage collections when the second began.
        private static long _lastTessellationTotal = -1;
        // The views summed at the last frame (their instance ids hashed): another set, the running total starts again.
        private static long _viewSet;
        private static int _gcAtStart = -1;
        private static double _slowUpdateMs, _slowRenderMs;

        public static bool Active;
        private static bool? _on;

        // ((0.25.1 TEST 3, "zooming is very laggy") The test menu's perf toggles: the lanes, the names, the weather overlay hidden, to see in
        // these lines what each costs; said in each line. ((Globe map, package 5) Each hides only its own drawings on the globe.)
        private static bool _hideLanes, _hideNames;
        // ((Globe map, package 3, second part) The lanes are the game's lines (GlobeLanes): hidden by this switch, or with our lines
        // not handed to the game (GlobeLines.ByGame off: the lane layer's crosses and rings go with them, as before).)
        public static bool HideLanes { get => _hideLanes || !GlobeLines.ByGame; set => _hideLanes = value; }
        // ((Globe map, package 4) The names on the globe (NameLayer): hidden by this switch, or with NameLayer.OnGlobe off.)
        public static bool HideNames { get => _hideNames || !NameLayer.OnGlobe; set => _hideNames = value; }
        // ((Globe map, package 4) The weather overlay, its draped image, marks, wind and lines (GlobeLines' "weather" group).)
        public static bool HideWeather;
        // ((Rework H4) The land fronts' parts: the line (on the globe GlobeFront: the line, its borders and glow), the division counters, the
        // key cities.)
        public static bool HideFrontLine, HideCounters, HideCities;
        // ((H TEST 1, K2, K3) The country borders (GlobeFront's) and the land tint (draped, GlobeDrape).)
        public static bool HideBorders, HideLandTint;
        // ((Rework I1c) The corps counters and the corps brackets.)
        public static bool HideCorps, HideBrackets;
        // ((Rework I2) The rail network's tracks and nodes.)
        public static bool HideRail;

        // ((0.25.1 TEST 3) Noesis' own work, from its views' stats (NoesisView.GetStats, the frame before): its update and render (ms), the
        // triangles it drew, the paths it tessellated, its geometry's size; summed over the window, the most in one frame, and the slowest
        // frame's own. The time our code never sees: a zoom's hitch is in here if it is Noesis', in neither if it is the game's.)
        private static NoesisView[] _views;
        private static float _viewsFoundAt = -100;
        private static double _noesisUpdateMs, _noesisRenderMs;
        private static long _tessellations, _slowTessellations;
        private static uint _maxTriangles, _maxGeometry, _slowTriangles;
        private static int _maxTessellations;
        private static bool _statsFailed;

        private static bool On => Active && (_on ??= Game.Session.CampaignDriver.DevTools);

        // By part, in order of first use: Stopwatch ticks and calls in the window.
        private static readonly Dictionary<string, (long Ticks, int Calls)> Parts = new Dictionary<string, (long, int)>();
        private static readonly List<string> Order = new List<string>();

        // From the patches below.
        private static long _viewTicks, _arrangeTicks;
        private static int _viewCalls, _arrangeCalls;
        // ((Land unit plates: the per-child arrange cost measured with about 250 plates) The
        // land plates' panels (UI/Map/FrontLayer, one per front and side): their own share of the panels' layout, how many of them were arranged
        // and how many plates they held, so the log can say what one plate costs a pan frame and what 250 would.
        public static readonly HashSet<MapPanel> PlatePanels = new HashSet<MapPanel>();
        private static long _plateTicks;
        private static int _plateCalls, _plateChildren;
        // (The untimed rest: Noesis' views' frames, their input, the map's hit tests, the game's main-thread queue.)
        private static long _viewFrameTicks, _guiTicks, _hitTestTicks, _schedulerTicks;
        private static int _guiCalls, _hitTestCalls;

        private static Matrix _last;
        private static bool _hasLast;
        private static int _frames, _moving;
        private static double _frameMs, _maxMs;
        private static float _windowEnd;

        public static long Start() => Stopwatch.GetTimestamp();

        public static void Add(string part, long start)
        {
            if (!On)
                return;
            long ticks = Stopwatch.GetTimestamp() - start;
            if (!Parts.TryGetValue(part, out var sum))
                Order.Add(part);
            Parts[part] = (sum.Ticks + ticks, sum.Calls + 1);
        }

        // Each frame of the campaign map, before its layers' frame.
        public static void Frame(MapBase map)
        {
            if (!On || map == null)
            {
                _lastTessellationTotal = -1;
                return;
            }
            Matrix m = map.ViewTransform.MapToViewMatrix;
            // ((Globe map, step 1) The centre compared too, as numbers within a hair (a fresh Location or the same one changed, a write-back's
            // float drift not counted as a move). Only here, in the timed build.)
            MapControl.Location centre = map.Center;
            double lat = centre?.Latitude ?? double.NaN, lon = centre?.Longitude ?? double.NaN;
            bool centreMoved = !double.IsNaN(_lastLat) && !double.IsNaN(lat) && (Math.Abs(lat - _lastLat) > CentreMovedDegrees || Math.Abs(lon - _lastLon) > CentreMovedDegrees);
            if (_hasLast && (m != _last || centreMoved))
                _moving++;
            (_last, _hasLast, _lastLat, _lastLon) = (m, true, lat, lon);
            double ms = UnityEngine.Time.unscaledDeltaTime * 1000.0;
            _frames++;
            _frameMs += ms;
            // (The stats are the last frame's, as the delta time is.)
            var (update, render, triangles, total, geometry) = NoesisStats();
            // (The stats' tessellations are a running total: this frame's are the step from the last; a total that
            // fell (a new view) counts from nothing.)
            int tessellations = (int)(_lastTessellationTotal < 0 ? 0 : total >= _lastTessellationTotal ? total - _lastTessellationTotal : total);
            _lastTessellationTotal = total;
            _noesisUpdateMs += update;
            _noesisRenderMs += render;
            _tessellations += tessellations;
            _maxTessellations = Math.Max(_maxTessellations, tessellations);
            _maxTriangles = Math.Max(_maxTriangles, triangles);
            _maxGeometry = Math.Max(_maxGeometry, geometry);
            if (ms > _maxMs)
                (_slowUpdateMs, _slowRenderMs, _slowTessellations, _slowTriangles) = (update, render, tessellations, triangles);
            _maxMs = Math.Max(_maxMs, ms);
            if (_gcAtStart < 0)
                _gcAtStart = GC.CollectionCount(0);
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now < _windowEnd)
                return;
            // (A still map's slow second at most once every StillLogSeconds, and none while fast-forwarding (its slices are slow
            // frames by design).)
            bool still = _moving == 0 && _maxMs > SlowFrameMs && !Game.Session.FastForwarding.Active && now >= _nextStillLog;
            if (still)
                _nextStillLog = now + StillLogSeconds;
            // ((Globe map, step 1) A still second every IdleLogSeconds besides, for the globe's idle frame times.)
            bool idle = _moving == 0 && !still && !Game.Session.FastForwarding.Active && now >= _nextIdleLog;
            if (idle)
                _nextIdleLog = now + IdleLogSeconds;
            if ((_moving > 0 || still || idle) && _frames > 0)
                Log();
            Reset();
            _windowEnd = now + WindowSeconds;
        }

        public static void Reset()
        {
            Parts.Clear();
            Order.Clear();
            _viewTicks = _arrangeTicks = 0;
            _viewCalls = _arrangeCalls = 0;
            _plateTicks = 0;
            _plateCalls = _plateChildren = 0;
            _frames = _moving = 0;
            _frameMs = _maxMs = 0;
            _viewFrameTicks = _guiTicks = _hitTestTicks = _schedulerTicks = 0;
            _guiCalls = _hitTestCalls = 0;
            TintLayer.Paints = 0;
            TintLayer.PaintTicks = 0;
            GlobeLines.Renders = 0;
            GlobeLines.RenderTicks = 0;
            _noesisUpdateMs = _noesisRenderMs = _slowUpdateMs = _slowRenderMs = 0;
            GroupsPlaced = 0;
            _gcAtStart = -1;
            _tessellations = _slowTessellations = 0;
            _maxTriangles = _maxGeometry = _slowTriangles = 0;
            _maxTessellations = 0;
        }

        // The Noesis views' stats summed (the game's UI may have more than one); found again every few seconds while none is.
        private static (double Update, double Render, uint Triangles, long Tessellations, uint Geometry) NoesisStats()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if ((_views == null || _views.Length == 0) && now - _viewsFoundAt > 5)
            {
                _viewsFoundAt = now;
                try
                {
                    _views = UnityEngine.Object.FindObjectsByType<NoesisView>(UnityEngine.FindObjectsSortMode.None);
                }
                catch (Exception e)
                {
                    _views = new NoesisView[0];
                    Plugin.Log.LogInfo($"Map perf: Noesis' views not found ({e.Message}).");
                }
            }
            double update = 0, render = 0;
            uint triangles = 0, geometry = 0;
            long tessellations = 0, viewSet = 17;
            if (_views == null)
            {
                _lastTessellationTotal = -1;
                return (0, 0, 0, 0, 0);
            }
            foreach (NoesisView view in _views)
            {
                if (view == null || !view.isActiveAndEnabled)
                    continue;
                // (A view not ready (its native view not made yet, or torn down) may throw: left out, said once.)
                ViewStats stats;
                try
                {
                    stats = view.GetStats();
                }
                catch (Exception e)
                {
                    if (!_statsFailed)
                        Plugin.Log.LogInfo($"Map perf: a Noesis view's stats not read ({e.GetBaseException().Message}).");
                    _statsFailed = true;
                    continue;
                }
                update += stats.UpdateTime;
                render += stats.RenderTime;
                triangles += stats.Triangles;
                tessellations += stats.Tessellations;
                geometry += stats.GeometrySize;
                unchecked
                {
                    viewSet = viewSet * 31 + view.GetInstanceID();
                }
            }
            // (A view destroyed: looked for again.)
            foreach (NoesisView view in _views)
                if (view == null)
                {
                    _views = null;
                    break;
                }
            // (Another set of views summed (one came, went, was switched off or its stats failed): their running total is
            // another, so the step from the last frame's starts again (Frame).)
            if (viewSet != _viewSet)
            {
                _viewSet = viewSet;
                _lastTessellationTotal = -1;
            }
            return (update, render, triangles, tessellations, geometry);
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        private static void Log()
        {
            double perFrame(long ticks) => Ms(ticks) / _frames;
            var line = new StringBuilder();
            line.Append($"Map perf ({_moving} of {_frames} frames moving in 1 s; frame {_frameMs / _frames:0.0} ms avg, {_maxMs:0.0} max; "
                        + $"lanes {(HideLanes ? "HIDDEN" : "as the game's lines")}{(HideNames ? ", names HIDDEN" : "")}{(HideWeather ? ", weather HIDDEN" : "")}"
                        + $"{(HideFrontLine ? ", front line HIDDEN" : "")}{(HideCounters ? ", counters HIDDEN" : "")}{(HideCities ? ", key cities HIDDEN" : "")}"
                        + $"{(HideBorders ? ", borders HIDDEN" : "")}{(HideLandTint ? ", land tint HIDDEN" : "")}"
                        + $"{(HideCorps ? ", corps HIDDEN" : "")}{(HideBrackets ? ", corps brackets HIDDEN" : "")}{(HideRail ? ", rail HIDDEN" : "")}"
                        + $"{(GlobeMap.On ? ", GLOBE" : GlobeMap.Black ? ", BLACK MAP (globe not made)" : ", globe not made yet")}): ");
            // ((0.25.1 TEST 3) Noesis' own share: ms per frame on average, and in the slowest frame.)
            // (The slowest frame's update and render apart (their sum overran the frame); the tessellations per frame.)
            line.Append($"Noesis update {_noesisUpdateMs / _frames:0.00} + render {_noesisRenderMs / _frames:0.00} ms/frame (slowest frame: update {_slowUpdateMs:0.0} ms, render {_slowRenderMs:0.0} ms, "
                        + $"{_slowTessellations} paths tessellated, {_slowTriangles} triangles), {_tessellations} paths tessellated in all ({_maxTessellations} most in a frame), "
                        + $"{_maxTriangles} triangles most, geometry {_maxGeometry / 1024} KB most; ");
            line.Append($"garbage collections {(_gcAtStart < 0 ? 0 : GC.CollectionCount(0) - _gcAtStart)}; map groups placed {GroupsPlaced} ({GroupsDrawn} drawn); ");
            // ((H TEST 1, K3) The land tint's paints: only when cells change hands, never on a zoom or pan.)
            line.Append($"land tint painted {TintLayer.Paints} ({Ms(TintLayer.PaintTicks):0.00} ms in all, {TintLayer.LastPixels} pixels the last); ");
            // ((Globe map, package 3) Our lines on the game's renderer: shown of the slots written, the points handed over (the game
            // re-projects these on every pan frame), and the groups' renders in the second (on a change only, never on a pan).)
            if (GlobeMap.On)
                line.Append(GlobeLines.Perf() + "; ");
            line.Append($"view changes {perFrame(_viewTicks):0.00} ms/frame ({_viewCalls} calls); ");
            // (What Noesis' stats leave out: its views' whole frame (NoesisView.UpdateInternal, the input, our handlers
            // and the render tree's commands with Noesis' update), and beside it the input (OnGUI, the map's hit tests within it) and the
            // game's main-thread queue (Scheduler.Update).)
            line.Append($"Noesis views' frame {perFrame(_viewFrameTicks):0.00} ms/frame ({Math.Max(0, perFrame(_viewFrameTicks) - _noesisUpdateMs / _frames):0.00} outside Noesis' update); "
                        + $"input (OnGUI) {perFrame(_guiTicks):0.00} ms/frame ({_guiCalls} events; of which the map's hit tests {perFrame(_hitTestTicks):0.00} ms, {_hitTestCalls}); "
                        + $"game scheduler {perFrame(_schedulerTicks):0.00} ms/frame; ");
            line.Append($"map panels' layout {perFrame(_arrangeTicks):0.00} ms/frame ({_arrangeCalls} panels)");
            // ((Land unit plates) The plates' panels' share, the cost of one plate arranged (every child of an arranged panel counts,
            // collapsed or not: MapPanel.ArrangeOverride walks them all) and what 250 plates would cost a frame. Not a gate: open point 6.)
            if (_plateCalls > 0)
            {
                double each = _plateChildren > 0 ? Ms(_plateTicks) * 1000 / _plateChildren : 0;
                line.Append($"; land plates' arrange {perFrame(_plateTicks):0.00} ms/frame ({_plateCalls} panels, {(double)_plateChildren / _frames:0} plates a frame: "
                            + $"{each:0.0} µs a plate, about {each * 250 / 1000:0.00} ms a frame at 250 plates)");
            }
            foreach (string part in Order)
            {
                var (ticks, calls) = Parts[part];
                // (A refresh, a few times a second: its time each; a frame's part: per frame.)
                line.Append(part.StartsWith("tick", StringComparison.Ordinal)
                    ? $"; {part} {Ms(ticks) / Math.Max(1, calls):0.00} ms each x{calls}"
                    : $"; {part} {perFrame(ticks):0.00}");
            }
            line.Append(".");
            Plugin.Log.LogInfo(line.ToString());
        }

        // --- The game's map, measured (only while On) ------------------------------------------------------------------------------------
        // Patched by hand, only with the developer tools, a Debug build (Install, as the campaign map comes up): never in a player's game.
        // A patch that fails takes nothing else with it (logged, at Info: only the timings miss its part).

        private static bool _installed;

        public static void Install()
        {
            if (_installed || !Game.Session.CampaignDriver.DevTools)
                return;
            _installed = true;
            var harmony = new Harmony(Plugin.Guid + ".mapperf");
            foreach (var (what, original, patch) in new (string, Func<MethodBase>, Type)[]
                     {
                         ("view changes", () => AccessTools.Method(typeof(MapBase), "OnViewportChanged", new[] { typeof(ViewportChangedEventArgs) }), typeof(ViewportPatch)),
                         ("map panels' layout", () => AccessTools.Method(typeof(MapPanel), "ArrangeOverride"), typeof(ArrangePatch)),
                         // (Patched only here, as the campaign map comes up (Noesis long initialised).)
                         ("Noesis views' frame", () => AccessTools.Method(typeof(NoesisView), "UpdateInternal"), typeof(ViewFramePatch)),
                         ("input", () => AccessTools.Method(typeof(NoesisView), "OnGUI"), typeof(GuiPatch)),
                         ("the map's hit tests", () => AccessTools.Method(typeof(SeapowerUI.ViewModels.InteractionStateBroker), "HandledEvent"), typeof(HitTestPatch)),
                         ("game scheduler", () => AccessTools.Method(typeof(Seapower.SceneEditor.Scheduler), "Update"), typeof(SchedulerPatch)),
                     })
            {
                try
                {
                    MethodBase target = original() ?? throw new MissingMethodException(what);
                    harmony.Patch(target, new HarmonyMethod(AccessTools.Method(patch, "Prefix")), new HarmonyMethod(AccessTools.Method(patch, "Postfix")));
                }
                catch (Exception e)
                {
                    Plugin.Log.LogInfo($"Map perf: {what} not timed ({e.GetBaseException().Message}).");
                }
            }
        }

        private static class ViewportPatch
        {
            private static void Prefix(out long __state) => __state = On ? Stopwatch.GetTimestamp() : 0;

            private static void Postfix(long __state)
            {
                if (__state == 0)
                    return;
                _viewTicks += Stopwatch.GetTimestamp() - __state;
                _viewCalls++;
            }
        }

        private static class ArrangePatch
        {
            private static void Prefix(out long __state) => __state = On ? Stopwatch.GetTimestamp() : 0;

            private static void Postfix(long __state, MapPanel __instance)
            {
                if (__state == 0)
                    return;
                long ticks = Stopwatch.GetTimestamp() - __state;
                _arrangeTicks += ticks;
                _arrangeCalls++;
                // ((Land unit plates) A plates' panel: its share and its children.)
                if (__instance != null && PlatePanels.Contains(__instance))
                {
                    _plateTicks += ticks;
                    _plateCalls++;
                    _plateChildren += __instance.Children.Count;
                }
            }
        }

        private static class ViewFramePatch
        {
            private static void Prefix(out long __state) => __state = On ? Stopwatch.GetTimestamp() : 0;

            private static void Postfix(long __state)
            {
                if (__state != 0)
                    _viewFrameTicks += Stopwatch.GetTimestamp() - __state;
            }
        }

        private static class GuiPatch
        {
            private static void Prefix(out long __state) => __state = On ? Stopwatch.GetTimestamp() : 0;

            private static void Postfix(long __state)
            {
                if (__state == 0)
                    return;
                _guiTicks += Stopwatch.GetTimestamp() - __state;
                _guiCalls++;
            }
        }

        private static class HitTestPatch
        {
            private static void Prefix(out long __state) => __state = On ? Stopwatch.GetTimestamp() : 0;

            private static void Postfix(long __state)
            {
                if (__state == 0)
                    return;
                _hitTestTicks += Stopwatch.GetTimestamp() - __state;
                _hitTestCalls++;
            }
        }

        private static class SchedulerPatch
        {
            private static void Prefix(out long __state) => __state = On ? Stopwatch.GetTimestamp() : 0;

            private static void Postfix(long __state)
            {
                if (__state != 0)
                    _schedulerTicks += Stopwatch.GetTimestamp() - __state;
            }
        }
    }
}
