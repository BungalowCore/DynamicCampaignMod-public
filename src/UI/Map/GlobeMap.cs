using System;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using MapControl;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using GeoPosition = SeaPower.GeoPosition;
using MapBase = MapControl.MapBase;
using MapPalette = SeaPower.LiveMap.MapPalette;
using MapTerrainEdits = SeaPower.LiveMap.MapTerrainEdits;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, step 1: the new globe is the campaign map, a total conversion with no old map left, and not behind a developer
    // switch) The campaign map IS the game's 0.9 globe, always; no
    // switch. It is made as the game's own globe test view makes one (MapGlobeTestViewModel): the map view model's projection set to
    // orthographic FIRST (MapInstance's constructor refuses any other), then one MapInstance with the terrain background and the geometry
    // overlay. Inside that constructor the view model's Instance is set; the MapBase in the game's CommonMap.xaml template sees it and
    // attaches, and the world (cameras, tiles, ECS world) is normally built right there, synchronously (MapInstance.Attach -> Evaluate ->
    // BuildWorld), so the "made in N ms" figure includes it; the two camera elements go into BackgroundElements by themselves (the terrain's
    // at 0, the overlay's at the end) and come out on Dispose. We never touch those elements. The game's flat terrain tiles come off.
    // On it: the fog, the land tint, the fleet areas' wash, the weather image and the front's glow draped on the sphere with the theatre's
    // frame (GlobeDrape, package 2 and 4); the theatre's hairline and all our lines by the game's own line renderer (GlobeOutline, GlobeLines,
    // package 3); the game's day and night from the campaign's clock (GlobeSun); its renders skipped while it is still (GlobeIdle, package 5).
    // What follows the projection stays as it was: the game's units and cities, our bases, flags, markers, rings, names.
    // Made from CampaignUI.Frame at the first frame the map's view is measured, before any layer's frame.
    // ((Globe map, package 5: if the globe cannot be made, a black map with an error)
    // Should the game's globe not be made (anything in its making throws, its constructor or this class; while the view is shown, no terrain
    // camera or the view's projection not orthographic after MaxChecks looks; or no measured map view within MaxWaitFrames shown frames): no
    // flat map. The globe taken down, the campaign's own projection back, the game's flat terrain tiles taken off (whether or not the globe
    // got as far as taking them off itself), the map black with our units, bases and counters on it (the game's MapPanel places them), one
    // error line in the log and, once a session, the campaign error window (CampaignUI.ShowError) with FailureText. ForceFailure tries the
    // constructor's path.
    // Torn down with the campaign screen (Detached, from CampaignUI.Detach: a battle started from the campaign, a save loaded, the campaign
    // closed; and again at Attach, a clean start whatever the last screen left); made again on the next screen's first measured frame.
    // Nothing in the campaign changes; nothing is saved.
    internal static class GlobeMap
    {
        // ((Globe map, package 5) To try the failure once in the game: true makes the globe's constructor fail on purpose (the
        // constructor's path; the timeouts and the check end in the same Fail).)
        internal const bool ForceFailure = false;

        public const string FailureTitle = "The campaign map could not be made.";
        public const string FailureText = "The campaign map could not be made on this version of the game. The campaign still runs, but the map is black. Please report this with your log file.";

        // The globe on the present map.
        public static bool On => _applied;
        // ((Globe map, package 5) The globe could not be made on this screen: the map is black.)
        public static bool Black => _failed;

        // ((Package 2: the contact screen's rings 19 % too wide east to west at Sasebo) A ring's east-west radius
        // for the game's MapEllipse.SemiMinorAxis, from nautical miles. On the globe the game builds an ellipse from two radii of arc
        // (MapArcTessellateSystem: both axes in degrees of a great circle, as its own ErrorEllipseViewModel gives metres / 111120), so a
        // circle is the same figure both ways. ((Package 5) On the black map of a globe that could not be made the campaign's flat
        // projection takes the minor axis in degrees of longitude: widened by the latitude, so a ring stays round there too.)
        public static float EastAxis(double nm, double latDeg) =>
            (float)(Black ? nm / 60 / Math.Max(0.05, Math.Cos(latDeg * Math.PI / 180)) : nm / 60);
        // (CampaignSession, as the map opens) The theatre framed on the globe (Core/Geo/GlobeFraming): ((open where the
        // flat map opened) only for a campaign with no opening view of its own (GlobeFraming.FramesTheatre). Otherwise the globe opens at the
        // centre and zoom CampaignSession set: the campaign's authored view at zoom 4, or back from a battle the battle area at zoom 6; the
        // game's own limits clamp it (OrthographicProjection.ConstrainViewport). Used once.
        public static bool FrameTheatre;

        // Anything to do this frame (CampaignUI.Frame calls Apply only then: no closure made on an ordinary frame).
        public static bool Busy => !_applied && !_failed || _checkAtFrame > 0;

        // (Open points 2 and 3's fallback, for a rebuild) The game's globe test makes both; false: the terrain alone (no ECS world, our lines
        // and the game's stay Noesis-drawn). ((Package 2) Keep it true: the palette is ticked only by the overlay (MapGeometryOverlay.Poll ->
        // MapPalette.Tick), so without it there is no terminator at all (the palette's TracksTerminator is set only in Tick and starts false:
        // the whole globe in day); and the theatre's hairline is drawn by it (GlobeOutline).)
        private static readonly bool WithGeometryOverlay = true;

        // The check of the built world this many frames after the globe is made; again while the view is not shown (uncounted), and at most
        // MaxChecks times while it is.
        private const int CheckAfterFrames = 30, MaxChecks = 10;
        // (Frames waited for a map view with a size before giving up on the globe; ((package 5) only frames where
        // the view is shown count: a view collapsed or hidden for a while at load is not failed for good).)
        private const int MaxWaitFrames = 300;

        private static bool _applied, _failed, _told;
        private static int _checkAtFrame, _checks, _waitFrames;
        private static MapInstance _instance;
        private static MapProjection _campaignProjection;

        // Each frame while Busy (CampaignUI.Frame, first thing, in a TickPart). `theatre`: campaign.json "bounds" to frame; `failed`: shows
        // the player the error window (CampaignUI.ShowError).
        internal static void Apply(SeapowerUI.MapViewModel map, MapBase view, GeoBounds theatre, Action<string, string> failed)
        {
            try
            {
                // (Not before the map's view is up and measured: the instance attaches through it, the framing needs its size.)
                // (Not forever either: no map, or a shown view that never gets a size, within MaxWaitFrames: the black map, the error.)
                if (map == null || view == null || view.RenderSize.Width <= 0 || view.RenderSize.Height <= 0)
                {
                    if (!_applied && !_failed && (view == null || view.IsVisible) && ++_waitFrames >= MaxWaitFrames)
                        Fail(map, failed, $"no measured map view in {MaxWaitFrames} frames: map {(map == null ? "missing" : "present")}");
                    return;
                }
                if (!_applied && !_failed)
                    Make(map, view, theatre, failed);
                if (_checkAtFrame > 0 && UnityEngine.Time.frameCount >= _checkAtFrame)
                    Check(map, view, failed);
            }
            catch (Exception e)
            {
                // ((Package 5) Anything thrown in the making or the check, outside the constructor's own try: the black map too.)
                if (!_failed)
                    Fail(map, failed, $"the globe's making threw: {e}");
            }
        }

        private static void Make(SeapowerUI.MapViewModel map, MapBase view, GeoBounds theatre, Action<string, string> failed)
        {
            var watch = Stopwatch.StartNew();
            // 1. The game's flat terrain tiles off: the globe draws its own terrain.
            MapTileLayer tiles = map.BackgroundElements.OfType<MapTileLayer>().FirstOrDefault();
            if (tiles != null)
                map.BackgroundElements.Remove(tiles);
            // 2. Orthographic before the instance (its constructor throws otherwise); the campaign's own projection kept for a failure.
            _campaignProjection = map.Projection;
            _applied = true;
            string framed = "opened where the campaign's view is";
            try
            {
                map.Projection = new OrthographicProjection();
                // 3. Where the campaign opens (the centre and zoom CampaignSession set: the authored view, or the battle area), clamped by the
                // game; only a campaign with no view of its own gets its theatre framed (FrameTheatre).
                if (FrameTheatre && theatre != null)
                {
                    var (lat, lon, zoom) = GlobeFraming.Frame(theatre.latMin, theatre.latMax, theatre.lonMin, theatre.lonMax, view.RenderSize.Width, view.RenderSize.Height);
                    map.Center = new GeoPosition(lat, lon);
                    map.Zoom = zoom;
                    framed = $"theatre framed at {lat:0.0}/{lon:0.0} zoom {zoom:0.00}";
                }
                FrameTheatre = false;
                if (ForceFailure)
                    throw new InvalidOperationException("forced by GlobeMap.ForceFailure");
                // 4. The game's globe, as its globe test makes it (but GlobalOnly terrain edits: MountedMission reads the mission folder, which
                // the campaign has none of). No MapDisplayState given: the overlay then takes the campaign map's own default one.
                // ((Package 2; day and night: the game's own) The battle map's palette (SceneMapViewModel): Auto
                // with a clock, the clock the campaign's (GlobeSun, worked out only when campaign time moves), the whole map's dark palette off.)
                // ((The day and night cycle as a layer that can be switched) The setting is GlobeSun's, Auto or Light by the map
                // layers' Day and night switch.)
                GlobeSun.Show(Game.Session.ModOptions.Current.ShowDayNight);
                var palette = new MapPalette(GlobeSun.Setting, GlobeSun.Clock, GlobeSun.NeverDark);
                var parts = new System.Collections.Generic.List<IMapComponent> { new MapTerrainBackground(palette, MapTerrainEdits.GlobalOnly) };
                // ((Package 2: outside the theatre darkened, with the edge line) The theatre's hairline is the game's own
                // line on its overlay (GlobeOutline: clipped at the horizon); without the overlay, a ribbon in GlobeDrape's mesh instead.)
                bool outline = WithGeometryOverlay && theatre != null && (GlobeDrape.HairlineByGame || GlobeDrape.DarkenByGame);
                // ((Package 3: lines on the sphere) Our lines' groups with it (GlobeLines: one source a group, rendered only when one
                // of its lines changed), after the hairline.)
                MapGeometryOverlay overlay = null;
                if (WithGeometryOverlay)
                {
                    var sources = new System.Collections.Generic.List<MapRenderable>();
                    if (outline)
                        sources.Add(new GlobeOutline(theatre, darken: GlobeDrape.DarkenByGame));
                    sources.AddRange(GlobeLines.Sources());
                    parts.Add(overlay = new MapGeometryOverlay(palette, null, sources));
                }
                // ((Package 2) Our fog, land tint and theatre frame in the terrain's camera: after the terrain, whose camera then exists.)
                if (theatre != null)
                    parts.Add(new GlobeDrape(theatre, darken: !(outline && GlobeDrape.DarkenByGame), hairline: !(outline && GlobeDrape.HairlineByGame)));
                _instance = new MapInstance(new MapInstance.Options { Name = "DCM campaign" }, map, new MapRegistry(), parts.ToArray());
                // ((Package 5) Its two cameras' renders skipped while it is still (GlobeIdle).)
                GlobeIdle.Attach(_instance, view, palette);
                // ((The range ring showed no circle) The map drawings' layer on the overlay's sources, as the game
                // registers its own with its battle map (MapDrawingLayer.AddMap): rings, rulers' lines and areas are drawn by the game's line
                // renderer only then. Off again with the globe (Detached, Fail). After the idle watch, which it wakes; never throws.
                DrawingTools.OnGlobe(overlay?.Sources);
            }
            catch (Exception e)
            {
                // (A world that failed while being built leaves the constructor with the map's Instance already set: taken down through it.)
                Fail(map, failed, $"its constructor threw: {e}");
                return;
            }
            _checks = 0;
            _checkAtFrame = UnityEngine.Time.frameCount + CheckAfterFrames;
            Plugin.Log.LogInfo($"Globe map made in {watch.ElapsedMilliseconds} ms (centre {map.Center._latitude:0.0}/{map.Center._longitude:0.0}, zoom {map.Zoom:0.00}, {framed}, "
                               + $"flat tiles {(tiles != null ? "taken off" : "NOT FOUND")}, overlay {(WithGeometryOverlay ? "yes" : "no")}). Pan and zoom; read the \"Map perf\" lines.");
        }

        // ((Globe map, package 5: a black map with an error) The globe not made: one error line, the globe down (the
        // reverse of making it), the campaign's own projection back so the game's MapPanels place our units, bases and counters as before, the
        // game's flat terrain tiles taken off (the timeout fails before Make took them off; their layer loads tiles by itself), so the map
        // stays black, and the player told once a session. Each step in its own try: one that throws leaves the others done.
        private static void Fail(SeapowerUI.MapViewModel map, Action<string, string> failed, string why)
        {
            Plugin.Log.LogError($"Globe map: the game's globe could not be made, the campaign map stays black ({why}).");
            _failed = true;
            _applied = false;
            _checkAtFrame = 0;
            try
            {
                GlobeIdle.Detach();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe map: the idle watch not let go ({e.Message}).");
            }
            // ((The range ring)The map drawings off the failed globe's sources (the kept layer outlives it); never throws.
            DrawingTools.OffGlobe();
            MapInstance instance = _instance;
            _instance = null;
            try
            {
                instance?.Dispose();
                map?.Instance?.Dispose();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe map: the failed globe not taken down cleanly: {e.Message}");
            }
            try
            {
                if (map != null && _campaignProjection != null && map.Projection is OrthographicProjection)
                    map.Projection = _campaignProjection;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe map: the campaign's projection not put back: {e.Message}");
            }
            _campaignProjection = null;
            try
            {
                MapTileLayer tiles = map?.BackgroundElements.OfType<MapTileLayer>().FirstOrDefault();
                if (tiles != null)
                    map.BackgroundElements.Remove(tiles);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe map: the flat terrain tiles not taken off: {e.Message}");
            }
            if (_told)
                return;
            _told = true;
            try
            {
                failed?.Invoke(FailureTitle, FailureText);
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Globe map: the error not shown to the player: {e}");
            }
        }

        // CheckAfterFrames after the globe was made: whether the game built its world here, for the owner's log;
        // looked at again while the view is not shown (a hidden view builds no world yet: uncounted) and, shown, up to MaxChecks times; still
        // none built: the black map.
        private static void Check(SeapowerUI.MapViewModel map, MapBase view, Action<string, string> failed)
        {
            _checkAtFrame = 0;
            MapTerrainBackground terrain = _instance?.Find<MapTerrainBackground>();
            MapGeometryOverlay overlay = _instance?.Find<MapGeometryOverlay>();
            bool camera = terrain?.Camera != null;
            // (A view whose projection never became orthographic draws no globe either.)
            bool orthographic = view.MapProjection is OrthographicProjection;
            bool built = camera && orthographic;
            // ((Package 5) In a try of its own: Apply's catch ends on the black map, and a line for the log must never cost a
            // globe that works.)
            try
            {
                Plugin.Log.LogInfo($"Globe map, {CheckAfterFrames} frames on: view attached {_instance?.IsAttached == true}, terrain camera {(camera ? "made" : "NOT made")}, "
                                   + $"geometry camera {(overlay == null ? "not asked" : overlay.GeometryCamera != null ? "made" : "NOT made")}, view projection {view.MapProjection?.GetType().Name}, "
                                   + $"zoom {view.ZoomLevel:0.00}, view {view.RenderSize.Width:0}x{view.RenderSize.Height:0}, visible {view.IsVisible}, "
                                   + $"background [{string.Join(", ", map.BackgroundElements.Select(e => e?.GetType().Name ?? "null"))}].");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe map: the check's log line failed ({e.Message}).");
            }
            if (built)
                return;
            // (A view not shown builds no world yet (MapInstance.Evaluate): looked at again, uncounted; shown, a few times more.)
            if (!view.IsVisible || ++_checks < MaxChecks)
            {
                _checkAtFrame = UnityEngine.Time.frameCount + CheckAfterFrames;
                return;
            }
            Fail(map, failed, camera
                ? $"the map's view projection is {view.MapProjection?.GetType().Name ?? "none"}, not orthographic"
                : "the game built no terrain camera; see the lines above from MapInstance/MapStep");
        }

        // (CampaignUI.Detach: a battle, a save loaded, the campaign closed; and CampaignUI.Attach, first) The globe taken down before its scene
        // goes (the scene's unload would retire it anyway, MapInstance.OnSceneUnloaded; Dispose is safe twice); the dying map is left as it is
        // (its view model goes with the screen); everything set for the next screen: its globe made at its first measured frame.
        internal static void Detached()
        {
            GlobeIdle.Detach();
            // ((The range ring)The map drawings off this globe's sources before it goes (the kept layer outlives it: a dead set
            // left in it would keep every drawing's context); on the next globe's when it is made. Never throws.
            DrawingTools.OffGlobe();
            MapInstance instance = _instance;
            _instance = null;
            try
            {
                instance?.Dispose();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Globe map: the globe not taken down with the screen: {e.Message}");
            }
            _campaignProjection = null;
            _applied = _failed = false;
            _checkAtFrame = _checks = _waitFrames = 0;
            // ((Globe map, package 3) No line of the last screen left in a globe group, whether or not its Detach
            // came (CampaignUI.Attach calls this first, before any layer makes its lines).)
            GlobeLines.Forget();
        }
    }
}
