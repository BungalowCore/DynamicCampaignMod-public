using System;
using System.Text;
using DynamicCampaignMod.Core.Geo;
using MapControl;
using Noesis;
using MapBase = MapControl.MapBase;
using MapCamera = SeaPower.LiveMap.MapCamera;
using MapGeometryCamera = SeaPower.LiveMap.MapGeometryCamera;
using MapPalette = SeaPower.LiveMap.MapPalette;
using MapPaletteChangedEventArgs = SeaPower.LiveMap.MapPaletteChangedEventArgs;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, package 5: the map no longer rendered when nothing changed or when it is covered) The game renders the campaign
    // globe EVERY frame: its terrain camera (MapCamera.LateUpdate: the terrain, our drape on it, a Noesis invalidation) and its line camera
    // (MapGeometryCamera.LateUpdate: the ECS sync that rebuilds every line's draw commands, two camera renders). It has no dirty flag and no
    // render-once call; its only switch frees the render textures (MapInstance.SetRendering), a rejected route (Visibility Hidden:
    // one frame over a destroyed texture, and a covering window at the screen's start would have tripped GlobeMap's check). So the two LateUpdates
    // are skipped WHOLE (Game/Patches/GlobeIdlePatch: never half, the lines' immediate draws live one frame), only for this globe's two cameras
    // (matched by identity: a battle's map is never touched), while this says Asleep (Core/Geo/IdleCounter):
    // - a window over the map is open (CampaignUI, as its panel opens or closes, and its Tick: only the Guide, "the whole screen but the bars",
    //   is one, leaving thin bands of map at its edges; the strip windows, INTEL, the reports and the war's end are capped in size, the Fleet
    //   column covers part): whatever the clock (which may run under the Guide: closing it wakes the map at once);
    // - or the campaign clock stands, no fast-forward runs and nothing woke the map in the last AwakeFrames frames.
    // The textures stay as last drawn and Noesis keeps showing them: a still map looks the same. Every change the cameras must draw wakes it
    // (Wake, the reasons below); the campaign UI's tick (~4 Hz) wakes it for exactly one frame (the heartbeat: what has no hook, a texture lost
    // on alt-tab). The count goes down first thing in CampaignDriver.Update (a fast-forward calls CampaignUI.Frame only now and then), before
    // every wake of the frame. ((Package 5) Drawn in the same frame: a mouse move (Noesis' update, order 0) and the game's MapStep
    // (order 50), before the cameras (100). A click, the wheel and keys arrive in NoesisView.OnGUI, after the cameras: drawn from the next
    // frame, so their wakes are one frame longer (PointerFrames).)
    // When in doubt it wakes: anything not hooked is at most one tick late while paused. On = false, the test menu's "Globe idle" off, or a
    // game member missing (GlobeIdlePatch patches nothing then): the prefixes return at once, the game renders every frame as before.
    // Per frame: the countdown here, three reads of Unity's input (anyKeyDown, the two mouse buttons' release), and two prefix calls (a field read, an identity compare); nothing
    // allocated. Every other wake comes from an input, an event or a change, never per frame.
    internal static class GlobeIdle
    {
        // The master switch (false: no patch is made at all; the game renders every frame as before).
        public const bool On = true;
        // ((Open point P5-1) The frames a change keeps the map awake: textures resized inside Noesis' render, the line picker's readback a few
        // frames late. More if icons jitter against the terrain after a pan or zoom while paused.)
        public const int AwakeFrames = 3;
        // ((Package 5) An input's wake: one frame longer (a click, the wheel or a key come after the cameras, in OnGUI). Raise to 6-8
        // if a hover on the game's lines lags while paused (the line picker's readback still pending when the map falls asleep).)
        public const int PointerFrames = AwakeFrames + 1;
        // ((P5-2) The heartbeat's frames at each campaign UI tick: one (three would be ~12 renders a second).)
        public const int HeartbeatFrames = 1;
        // ((P5-4) false: asleep only by the clock, a covering window no longer counts.)
        public const bool SleepWhenCovered = true;
        // (A Debug build's log, while the map timings are on: one line this often.)
        private const float LogSeconds = 5;

        // --- Read by the prefixes every frame (fields: a read each) ---
        internal static bool Asleep;
        internal static MapCamera Terrain;
        internal static MapGeometryCamera Geometry;

        // Every patch in (GlobeIdlePatch.Apply); without it never asleep.
        internal static bool Patched;

        // The test menu's chip (Cheats: "Globe idle"), for this session: off, every frame rendered, to compare in the "Globe idle" lines.
        private static bool _skipping = true;
        public static bool Skipping
        {
            get => _skipping;
            set
            {
                _skipping = value;
                if (!value)
                    Asleep = false;
            }
        }

        // The reasons a wake is counted under (the log's "woken" list).
        internal const int Heartbeat = 0, Pointer = 1, Viewport = 2, Palette = 3, Dirty = 4, Sources = 5, Layers = 6, Tiles = 7, Paths = 8, Drape = 9,
                           Fog = 10, Tint = 11, Switch = 12, DayNight = 13, Uncovered = 14, Made = 15, Shown = 16, Focus = 17, Clock = 18, Input = 19;
        private static readonly string[] Reasons =
        {
            "tick", "pointer", "viewport", "palette", "dirty", "sources", "layers", "tiles", "paths", "drape",
            "fog", "tint", "switch", "day and night", "uncovered", "made", "shown", "focus", "clock", "input",
        };
        private static readonly int[] Woken = new int[Reasons.Length];

        private static readonly IdleCounter Counter = new IdleCounter(AwakeFrames);
        private static MapBase _view;
        // ((Package 5) The campaign view's Noesis root: clicks, the wheel and keys anywhere on the screen (a panel, a strip window,
        // a hotkey) may restyle a game line, which reaches the line camera only through its skipped sync.)
        private static UIElement _root;
        private static MapPalette _palette;
        private static MapTerrainBackground _terrain;
        private static MapGeometryOverlay _overlay;
        private static int _rendered, _skipped;
        private static float _windowStart = -1;

        private static bool Working => On && _skipping && Patched;

        // Something the cameras must draw changed: awake this frame and the next ones (`frames` in all). A field set and a count; nothing at
        // all with no globe up (a battle's map marks its sources dirty every frame through the same patched members).
        public static void Wake(int reason, int frames = AwakeFrames)
        {
            if (_view == null)
                return;
            Woken[reason]++;
            Counter.Wake(frames);
            if (Asleep)
                Asleep = Counter.Asleep;
        }

        // First thing in CampaignDriver.Update, every frame of the campaign (fast-forward too). Last frame counted as the cameras saw it.
        public static void Frame()
        {
            if (_view == null)
                return;
            if (Asleep)
                _skipped++;
            else
                _rendered++;
            bool asleep = Counter.Frame(!SeaPower.GameTime.IsPaused(), Game.Session.FastForwarding.Active);
            Asleep = asleep && Working;
            // ((Package 5) The clock stopped or started (a pause clicked in OnGUI, after last frame's decision): counted.)
            if (Counter.ClockChanged)
                Woken[Clock]++;
            // (The game's hotkeys go through Unity's input, not Noesis: a key or button pressed this frame wakes the map.
            // (And a mouse button let go: a menu item or a button in a popup (the orders menu, the tools flyout) acts on the release,
            // and a popup's events may not reach the screen's root.) Three property reads a frame, accepted for that.)
            if (UnityEngine.Input.anyKeyDown || UnityEngine.Input.GetMouseButtonUp(0) || UnityEngine.Input.GetMouseButtonUp(1))
                Wake(Input, PointerFrames);
        }

        // ((Package 5) `covered`: the Guide open (CampaignUI's panel handler, as it opens or closes, and its Tick as a backstop).
        // Closed: woken at once (the clock may have run under it).
        public static void Cover(bool covered)
        {
            if (_view == null)
                return;
            bool was = Counter.Covered;
            Counter.Cover(SleepWhenCovered && covered);
            if (was && !Counter.Covered)
                Wake(Uncovered);
        }

        // (CampaignUI.Tick, a few times a second) `covered`: a window over the whole map is open. The heartbeat, the cameras looked up again
        // (a world built again has new ones: until then not matched, so rendered), the log line now and then.
        public static void Tick(bool covered)
        {
            if (_view == null)
                return;
            Cover(covered);
            Wake(Heartbeat, HeartbeatFrames);
            Cameras(log: false);
            if (MapPerf.Active && Game.Session.CampaignDriver.DevTools)
                LogNow();
        }

        // (GlobeMap.Make, the globe just made) Its view, palette and parts watched; its two cameras taken, and awake. Never throws into GlobeMap
        // (whose catch would take the globe down for the black map): a failure here leaves the globe rendering every frame.
        public static void Attach(MapInstance instance, MapBase view, MapPalette palette)
        {
            try
            {
                Watch(instance, view, palette);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Globe idle: the globe not watched, it renders every frame: {e}");
                try
                {
                    Detach();
                }
                catch (Exception again)
                {
                    Plugin.Log.LogWarning($"Globe idle: not let go cleanly: {again.Message}");
                }
            }
        }

        private static void Watch(MapInstance instance, MapBase view, MapPalette palette)
        {
            Detach();
            if (instance == null || view == null)
                return;
            _view = view;
            _palette = palette;
            _terrain = instance.Find<MapTerrainBackground>();
            _overlay = instance.Find<MapGeometryOverlay>();
            view.ViewportChanged += OnViewport;
            view.GeoPrimitiveRegistered += OnPath;
            view.GeoPrimitiveUnregistered += OnPath;
            // (The MapBase's own Noesis input, not the game's MapPointer calls: those come only through its InteractionStateBroker,
            // which may not be on the campaign map. Handlers called on input only, never per frame.)
            view.PreviewMouseMove += OnMove;
            view.MouseLeave += OnMove;
            view.PreviewMouseDown += OnButton;
            view.PreviewMouseUp += OnButton;
            view.PreviewMouseWheel += OnWheel;
            // (The view shown again: the game remade its camera textures (MapInstance resumed), empty until drawn.)
            view.IsVisibleChanged += OnVisible;
            if (palette != null)
                palette.Changed += OnPalette;
            // ((Package 5) The screen's root, the topmost element above the map: clicks, the wheel and keys anywhere (input only).)
            DependencyObject top = view;
            for (DependencyObject up = VisualTreeHelper.GetParent(view); up != null; up = VisualTreeHelper.GetParent(up))
                top = up;
            if (!ReferenceEquals(top, view) && top is UIElement root)
            {
                _root = root;
                root.PreviewMouseDown += OnButton;
                root.PreviewMouseUp += OnButton;
                root.PreviewMouseWheel += OnWheel;
                root.PreviewKeyDown += OnKey;
            }
            _rendered = _skipped = 0;
            Array.Clear(Woken, 0, Woken.Length);
            _windowStart = UnityEngine.Time.realtimeSinceStartup;
            Wake(Made);
            Cameras(log: true);
        }

        // (GlobeMap: the globe taken down, or not made: the black map) Everything let go; awake, nothing matched.
        public static void Detach()
        {
            Asleep = false;
            Terrain = null;
            Geometry = null;
            Counter.Reset();
            MapBase view = _view;
            UIElement root = _root;
            MapPalette palette = _palette;
            _view = null;
            _root = null;
            _palette = null;
            _terrain = null;
            _overlay = null;
            // (Never throws into the screen's teardown (GlobeMap.Detached, Fail): a dying view's handlers are let go as far as they go; the
            // palette, a plain object, first and on its own.)
            try
            {
                if (palette != null)
                    palette.Changed -= OnPalette;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe idle: the old globe's palette not let go ({e.Message}).");
            }
            try
            {
                if (root != null)
                {
                    root.PreviewMouseDown -= OnButton;
                    root.PreviewMouseUp -= OnButton;
                    root.PreviewMouseWheel -= OnWheel;
                    root.PreviewKeyDown -= OnKey;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe idle: the screen's input handlers not all let go ({e.Message}).");
            }
            try
            {
                if (view != null)
                {
                    view.ViewportChanged -= OnViewport;
                    view.GeoPrimitiveRegistered -= OnPath;
                    view.GeoPrimitiveUnregistered -= OnPath;
                    view.PreviewMouseMove -= OnMove;
                    view.MouseLeave -= OnMove;
                    view.PreviewMouseDown -= OnButton;
                    view.PreviewMouseUp -= OnButton;
                    view.PreviewMouseWheel -= OnWheel;
                    view.IsVisibleChanged -= OnVisible;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe idle: the old globe's handlers not all let go ({e.Message}).");
            }
        }

        private static void OnViewport(object sender, ViewportChangedEventArgs e) => Wake(Viewport);
        private static void OnPath(MapPath path) => Wake(Paths);
        private static void OnMove(object sender, MouseEventArgs e) => Wake(Pointer, PointerFrames);
        private static void OnButton(object sender, MouseButtonEventArgs e) => Wake(Pointer, PointerFrames);
        private static void OnWheel(object sender, MouseWheelEventArgs e) => Wake(Pointer, PointerFrames);
        private static void OnKey(object sender, KeyEventArgs e) => Wake(Input, PointerFrames);
        private static void OnPalette(object sender, MapPaletteChangedEventArgs e) => Wake(Palette);
        private static void OnVisible(object sender, DependencyPropertyChangedEventArgs e) => Wake(Shown);

        // The globe's two cameras, as its parts have them now (null until the world is built). A new one: awake, said once.
        private static void Cameras(bool log)
        {
            MapCamera terrain;
            MapGeometryCamera geometry;
            try
            {
                terrain = _terrain?.Camera;
                geometry = _overlay?.GeometryCamera;
            }
            catch (Exception e)
            {
                terrain = null;
                geometry = null;
                if (Terrain != null || Geometry != null || log)
                    Plugin.Log.LogWarning($"Globe idle: the globe's cameras not read ({e.Message}); the globe renders every frame.");
            }
            bool changed = !ReferenceEquals(terrain, Terrain) || !ReferenceEquals(geometry, Geometry);
            Terrain = terrain;
            Geometry = geometry;
            if (!changed && !log)
                return;
            Wake(Made);
            string state = !On ? "switched off (GlobeIdle.On)" : !Patched ? "NOT patched (the globe renders every frame)" : _skipping ? "on" : "OFF (the test menu)";
            Plugin.Log.LogInfo($"Globe idle: watching the campaign globe's terrain camera ({Name(terrain)}) and line camera ({Name(geometry)}); skipping {state}; "
                               + $"awake {AwakeFrames} frames after a change, {HeartbeatFrames} at each UI tick{(SleepWhenCovered ? ", asleep under the Guide" : "")}.");
        }

        private static string Name(UnityEngine.Object o) => o == null ? "not built yet" : $"{o.GetType().Name} '{o.name}' #{o.GetInstanceID()}";

        // (A Debug build, the map timings on) One line every LogSeconds: frames rendered and skipped, and what woke the map.
        private static void LogNow()
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (_windowStart < 0)
                _windowStart = now;
            if (now - _windowStart < LogSeconds)
                return;
            var line = new StringBuilder();
            line.Append($"Globe idle ({(!Working ? Patched ? "OFF, the test menu" : "not patched" : Counter.Covered ? "on, covered" : "on")}): {_rendered} frames rendered, {_skipped} skipped "
                        + $"in {now - _windowStart:0.0} s; woken:");
            bool any = false;
            for (int k = 0; k < Woken.Length; k++)
                if (Woken[k] > 0)
                {
                    line.Append(any ? ", " : " ").Append(Reasons[k]).Append(' ').Append(Woken[k]);
                    any = true;
                }
            line.Append(any ? "." : " nothing.");
            Plugin.Log.LogInfo(line.ToString());
            _rendered = _skipped = 0;
            Array.Clear(Woken, 0, Woken.Length);
            _windowStart = now;
        }
    }
}
