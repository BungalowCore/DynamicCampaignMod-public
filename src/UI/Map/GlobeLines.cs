using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using DynamicCampaignMod.Core.Geo;
using MapControl;
using Noesis;
using GeoPosition = SeaPower.GeoPosition;
using MapBase = MapControl.MapBase;
using NColor = Noesis.Color;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, package 3: lines on the sphere,
    // step 1 and step 3) Our BakedLines on the globe, stroked by the game's own GPU line renderer, as the theatre's hairline is (GlobeOutline): one
    // MapRenderable a group of lines on the game's geometry overlay (GlobeMap.Make hands them all over with the hairline). Not hundreds of Noesis
    // MapPolylines: each of those is walked by the game every frame, and one whose Locations is a List is copied and projected again every frame;
    // a source of ours costs nothing between two renders.
    // A line joins its group by its GlobeGroup (set once as it is made) and leaves it as it leaves the tree (BakedLine's Unloaded and Loaded:
    // a layer that takes its lines off and makes new ones, the datums at a sweep, leaves nothing behind). Every change to a line (points, colour, width, dashes, shown or hidden) marks its group dirty; the game renders a dirty group once at its next
    // frame (MapStep.LateUpdate), so a group renders only when one of its lines changed: the rail and the sectors once (and after a zoom step
    // that changes their fade); the datums at a sweep; the land plans at a zoom half-step of their heads (once it has settled); the waypoint
    // drafts on the frames of a drag. A pan never renders one (the game re-projects the points itself, its own work).
    // Render walks the group's lines in order, polylines first then polygons (an Area line), and writes each into the slot at its position:
    // - hidden (collapsed itself or under a collapsed parent, not under the map, faded under 1/255, no stroke, fewer than two points):
    //   Visible(false) and NO points (EmptyWhenHidden): the game re-projects every polyline that has points on every pan frame, hidden
    //   or not (OrthoPolylineProjectSystem ignores the enabled state);
    // - shown: its brush's colour, times the brush's opacity and the opacity of the line and every parent up to the map (walked here only),
    //   day and night alike as the flat map's; its width in screen pixels (at least 1, the game's); its dash pattern in pixels (GlobePath.DashPx,
    //   Dashes); its points densified (BakedLine.GlobePoints: a point every PointStepDeg along the flat map's straight legs); not pickable
    //   (no pick ids taken; hovers stay our own).
    // Then every slot it ever opened beyond those, hidden with no points (the high-water mark, Core/Geo/GlobeSlotLedger): left to the game, a
    // slot not asked for is only hidden and keeps its points for ever. Slots are never destroyed on a toggle; the game destroys them all with
    // the overlay (Sources.Clear in its Dispose), and each new globe gets the groups again.
    // The layer bytes: under the game's routes and our rings (all Noesis MapPaths sit at 128), over its graticule and our hairline (64); the
    // waypoint layer's boxes, drafts and limit over the routes (Interaction). Lines lie over the terrain and our drape, under every Noesis
    // element (icons, labels, counters), as on the flat map. ((The first part)The bytes order lines among lines only: the game
    // draws every fill (the airway bands, the corridor, the corps outlines' hulls, the storm cone) before every line, whatever their bytes.)
    // ((Package 3, second part: they fade in a few
    // steps, adjusting just after each zoom ends) The zoom fades (rail, sectors, the country borders, the front's arrowheads, the land plans'
    // heads) read FadePpd on the globe: the zoom only once it has stood still SettleSeconds, in steps of FadeStep zoom levels, so a fading layer
    // restyles its group once after a zoom, never during one. The layers that fade already read the zoom every frame or every refresh; FadePpd
    // adds two property reads and a compare there, nothing on a pan.
    // (Package 3, second part) Besides the BakedLine groups, sources of prepared shapes (GlobeShapes) for what is not a BakedLine on the globe:
    // the sea lanes (GlobeLanes), the front line, its side lines and arrowheads, the country borders and the corps outlines (GlobeFront). And
    // every forwarded line's points thinned first (ThinDeg) before they are densified.
    internal static class GlobeLines
    {
        // --- The switches (one constant each) ----------------------------------------------
        // The lines handed to the game's renderer; false: none of our lines drawn (as in package 2), nor the isobars' numbers.
        public static readonly bool ByGame = true;
        // Dashed lines dashed; false: every line solid (to compare, or should the game's dashes look wrong).
        public static readonly bool Dashes = true;
        // A point at least this often (degrees) along each leg: the flat map's straight course, not the game's great circle.
        public static readonly double PointStepDeg = 1.0;
        // A hidden line's slot given no points; false: Visible(false) keeping them (to compare the pan cost in "Map perf").
        public static readonly bool EmptyWhenHidden = true;
        // (The zoom fades on the globe, in steps after a zoom settles; false: they
        // follow the zoom frame by frame, as on the flat map (FadePpd).)
        public static readonly bool ZoomFades = true;
        // The fades' step in zoom levels, and how long the zoom must stand still (real seconds) before the fading layers restyle.
        public static readonly float FadeStep = 0.25f, SettleSeconds = 0.2f;
        // ((The first part's count: the rail handed the game about 14,500 points re-projected on every pan
        // frame) Each forwarded line's points within this many degrees of the course between the points kept dropped (GlobePath.Thin): 0.0005
        // degrees is 55 m, under half a pixel at zoom 10 (728 px a degree). ((Package 3) The campaign map's real deepest zoom is
        // not known (the game's default ceiling is 20, MapBase.MaxZoomLevel): past zoom 11 a corner may show cut.) 0: none dropped.
        public static readonly double ThinDeg = 0.0005;
        // The airways' bands (test menu) as one filled polygon a band, a box in degrees made once (GlobePath.Band); false: hidden on the globe.
        public static readonly bool AirwayBands = true;
        // Whether a line is shown read from its own and its parents' Visibility up to the map (as set, at once); false: Noesis' IsVisible alone
        // (brought up to date at its layout; the layers' Restyle may then come a frame early).
        public static readonly bool VisibleByTree = true;
        // ((Packages 3 to 5: the rail and sea supply lines were far too thick) Every width we hand the game's
        // line renderer (GlobeLineGroup: a BakedLine's StrokeThickness; GlobeShapes: a shape's Thickness) is multiplied by this: a correction for
        // how fat the game's renderer draws. Measured on in-game screenshots (screen pixels at 100 %): a lane handed 4 px showed
        // about 7 thick, the rail's track handed 1.2 about 2, its ties handed 4.5 about 8.5 across; but every length along a line came out as
        // handed (the lanes' dash 6.4 and period 10.4 px, the ties' 1.1 px dash and 12.4 px period). So only the width across is fattened, by
        // about 1.75 to 1.9: the widths our layers set are now the widths wanted ON SCREEN, and this turns them into what the game must get.
        // The game draws at least 1 (MapPolylineEmitSystem: max(Thickness, 1)), about 1 / WidthScale on screen: a layer wanting thinner than
        // that lowers its alpha instead (ThinAlpha). To tune: a line set to 2 px that shows 3 wants this lower (2 / 3 of it), one that shows 1.5
        // wants it higher; 1 hands the widths over unchanged (the earlier look).
        public static readonly float WidthScale = 0.57f;

        // A line wanted `px` wide on screen: its alpha's share where the game's least width (1, about 1 / WidthScale on screen) is wider, so
        // it carries the ink of a `px` line (1 where `px` can be drawn as it is). For the layers that want thinner than the floor: the lanes'
        // feeders and the enemy's, the rail.
        public static float ThinAlpha(double px) => (float)Math.Max(0, Math.Min(1, px * WidthScale));

        // The groups' keys (BakedLine.GlobeGroup) and their layer bytes (MapLayer: Furniture 64, Default 128).
        // ((Package 3, second part) "lanes-air": the airlifts' lines and the hovered lane's corridor band (LaneLayer's BakedLines), over the lanes.)
        // ((The first part) "horizon": the selected unit's ring alone, so its move (every 0.2 nm, each frame at a fast
        // clock) renders one line, not every intel line. Intel 96 and plans 100-102 apart; the waypoint group from 138, its typhoon stretches
        // (138, 139) under the boxes, drafts and limit (140).)
        // ((1.0.4 contact rings) "ring": the selected group's contact ring alone (ContactRingLayer), as the horizon's; "contact": a pending
        // contact's three outlines and the line between its two ends (EngagementLayer), made once per contact; both over the intel lines.)
        public const string Rail = "rail", Sectors = "sector", Intel = "intel", Weather = "weather", Waypoint = "waypoint", Plans = "plans", Airways = "airway",
            LanesAir = "lanes-air", Horizon = "horizon", Ring = "ring", Contact = "contact";
        public const byte SectorsLayer = 84, AirwaysLayer = 86, RailLayer = 88, IntelLayer = 96, PlansLayer = 100, WeatherLayer = 104, Interaction = 138,
            LanesAirLayer = 92, RingLayer = 106, ContactLayer = 108;
        // ((Package 3, second part) The prepared shapes' bytes: the country borders under everything of ours (80), the corps outlines (82), the sea
        // lanes (90 the enemy's, 91 ours over them), the front line (94 its core, 95 its side lines, 97 its arrowheads: their own source since
        // package 3).)
        public const byte BordersLayer = 80, BracketsLayer = 82, EnemyLanesLayer = 90, OurLanesLayer = 91, FrontCoreLayer = 94, FrontSideLayer = 95, FrontTeethLayer = 97;

        private static readonly GlobeLineGroup[] Groups =
        {
            new GlobeLineGroup(Sectors, SectorsLayer), new GlobeLineGroup(Airways, AirwaysLayer), new GlobeLineGroup(Rail, RailLayer),
            new GlobeLineGroup(Intel, IntelLayer), new GlobeLineGroup(Plans, PlansLayer), new GlobeLineGroup(Weather, WeatherLayer),
            new GlobeLineGroup(Waypoint, Interaction), new GlobeLineGroup(LanesAir, LanesAirLayer), new GlobeLineGroup(Horizon, IntelLayer),
            new GlobeLineGroup(Ring, RingLayer), new GlobeLineGroup(Contact, ContactLayer),
        };

        // ((Package 3, second part) The prepared shapes' sources: the sea lanes (GlobeLanes), the country borders, the front line with its side
        // lines and arrowheads, the corps outlines (GlobeFront).)
        public static readonly GlobeShapes Lanes = new GlobeShapes("lanes"), Borders = new GlobeShapes("borders"), Front = new GlobeShapes("front"),
            Brackets = new GlobeShapes("corps outlines"), Heads = new GlobeShapes("front arrowheads");
        private static readonly GlobeShapes[] Shapes = { Borders, Brackets, Lanes, Front, Heads };

        // (MapPerf, since its last reset) The groups' renders and their time in Stopwatch ticks.
        public static int Renders;
        public static long RenderTicks;

        // The group of that key (null: no such group: the line stays hidden on the globe).
        public static GlobeLineGroup Group(string key)
        {
            foreach (GlobeLineGroup group in Groups)
                if (group.Key == key)
                    return group;
            return null;
        }

        // (GlobeMap.Make) What goes on the overlay with the hairline; one line in the log, which way the switches went.
        public static IEnumerable<MapRenderable> Sources()
        {
            int lines = 0;
            foreach (GlobeLineGroup group in Groups)
                lines += group.Count;
            Plugin.Log.LogInfo(ByGame
                ? $"Globe lines: {Groups.Length} groups and {Shapes.Length} shape sources handed to the game's line renderer ({lines} lines waiting; dashes {(Dashes ? "on" : "OFF")}, "
                  + $"a point every {PointStepDeg:0.##} degrees, thinned to {ThinDeg:0.####} degrees, hidden lines {(EmptyWhenHidden ? "emptied" : "KEEP THEIR POINTS")}, "
                  + $"zoom fades {(ZoomFades ? $"in steps of {FadeStep:0.##} after {SettleSeconds:0.##} s still" : "FOLLOWING EVERY ZOOM FRAME")}, airway bands {(AirwayBands ? "as polygons" : "hidden")}, "
                  + $"shown {(VisibleByTree ? "by the tree's Visibility" : "by IsVisible")}; widths x{WidthScale:0.##} (the renderer's fattening corrected; 1 = as set); lanes {(GlobeLanes.Dashes ? "dashed" : "SOLID")}, lane tracks {(GlobeLanes.Offsets ? "1 nm apart" : "ON THEIR CENTRELINE")}; "
                  + $"front borders {(GlobeFront.ShowBorders ? "on" : "OFF")}, arrowheads {(GlobeFront.Teeth ? "on" : "OFF")}, corps outlines {(GlobeFront.Outlines ? "redrawn" : "HIDDEN")}, "
                  + $"glow {(GlobeFront.Glow ? "draped" : "OFF")}; hover {(HoverOn ? "on the sphere" : "OFF")})."
                : "Globe lines: NOT handed to the game (GlobeLines.ByGame off): our lines stay hidden on the globe.");
            var sources = new List<MapRenderable>();
            if (ByGame)
            {
                sources.AddRange(Groups);
                sources.AddRange(Shapes);
            }
            return sources;
        }

        // A line's points as the game gets them: thinned (ThinDeg), densified (PointStepDeg), -180..180. Made once per change by the caller.
        public static List<GeoPosition> Points(double[] lat, double[] lon)
        {
            var (tLat, tLon) = GlobePath.Thin(lat, lon, ThinDeg);
            var (dLat, dLon) = GlobePath.Densify(tLat, tLon, PointStepDeg);
            var points = new List<GeoPosition>(dLat.Length);
            for (int i = 0; i < dLat.Length; i++)
                points.Add(new GeoPosition(dLat[i], dLon[i]));
            return points;
        }

        // --- The zoom fades on the globe ----------------------------------------------------------------------------------------------------

        private const double MetresPerDegree = 111319.49079327358;
        // ((Package 3)The settle-and-step rule in Core, tested: Core/Geo/ZoomSettle.)
        private static readonly ZoomSettle Settle = new ZoomSettle(FadeStep, SettleSeconds);
        private static int _zoomLogs;

        // The pixels a degree the fading layers fade by: with ZoomFades, the zoom only once it has stood still SettleSeconds (read here from the
        // map's ZoomLevel, a property read; any caller's frame may settle it), rounded to FadeStep: so it changes once after a zoom ends, and the
        // layers comparing it restyle then. ZoomFades off (the fallback): `ppd` as it is, the fades following the zoom frame by frame, each layer
        // restyling its lines at each of its own fade steps during a zoom (costlier).
        public static double FadePpd(MapBase map, double ppd)
        {
            if (map == null || !ZoomFades)
                return ppd;
            float stepped = Settle.Read(map.ZoomLevel, UnityEngine.Time.realtimeSinceStartup, out bool changed);
            if (changed && _zoomLogs++ < 5)
                Plugin.Log.LogInfo($"Globe lines: zoom step {stepped:0.00} settled ({ViewTransform.ZoomLevelToScale(stepped) * MetresPerDegree:0.#} px a degree at the centre): the fading layers restyle once.");
            return ViewTransform.ZoomLevelToScale(stepped) * MetresPerDegree;
        }

        // --- Hover on the globe -------------------------------------------------------------------------------------------------------------

        // ((Package 3, second part) Our lines' tips measured on the sphere (Core/Geo/GlobeHit); false: no line tips on the globe.)
        public static readonly bool HoverOn = true;
        private static bool _hoverLogged;

        // On the globe: the cursor's point (`view`, the map's own pixels) and the tolerance in nm that `px` screen pixels are: px / (pixels a
        // metre, ViewTransform.Scale) / 1852. False off the disc (TryViewToGeoPosition: ViewToLocation would give the globe's centre there), or
        // with HoverOn off. ((Package 3)The centre's scale alone: the projection's relative scale at the point is the geometric
        // mean of the radial and the tangential ones (OrthographicProjection: sqrt of the view frame's z), which grew the tolerance toward the
        // limb in both directions; with the centre's, near the limb it is right along the limb and tight across it, a tip there wants the
        // cursor closer.) ((Package 5) False on the black map of a globe that could not be made: no tips over
        // lines that are not drawn.)
        public static bool HoverAt(MapBase map, Point view, double px, out GeoPoint at, out double nm)
        {
            at = default;
            nm = 0;
            if (!HoverOn || GlobeMap.Black || map == null || !map.TryViewToGeoPosition(view, out GeoPosition geo))
                return false;
            double scale = map.ViewTransform.Scale;
            if (!(scale > 0))
                return false;
            nm = px / scale / 1852;
            double lon = Game.Session.CampaignSession.Sim?.State.Definition.bounds.Continuous(geo._longitude) ?? geo._longitude;
            at = new GeoPoint(geo._latitude, lon);
            if (!_hoverLogged)
            {
                _hoverLogged = true;
                Plugin.Log.LogInfo($"Globe hover: sphere test (tolerance {px:0} px = {nm * 1.852:0.0} km at the cursor).");
            }
            return true;
        }

        // A group to look at its lines again at the next frame: for a layer whose root it just collapsed or showed (should Noesis not raise
        // IsVisibleChanged on the lines under it) or whose parent's opacity it changed. Main thread only.
        public static void Restyle(string key) => Group(key)?.MarkDirty();

        // ((Package 3)A mouse button held: the map is being dragged (a pan); our tips do no sums on its frames.)
        public static bool ButtonHeld(MouseEventArgs args) =>
            args != null && (args.LeftButton == MouseButtonState.Pressed || args.RightButton == MouseButtonState.Pressed || args.MiddleButton == MouseButtonState.Pressed);

        // ((The first part)A layer about to clear its canvas of lines and make new ones (the datums, the satellites, the horizon):
        // its lines leave their groups at once, not trusting Unloaded to come for each.)
        public static void LetGo(Panel panel)
        {
            if (panel == null)
                return;
            foreach (UIElement child in panel.Children)
                if (child is BakedLine line)
                    line.GlobeGroup = null;
        }

        // (BakedLine.Forget, CampaignUI.Detach) No line of a map taken down kept.
        internal static void Forget()
        {
            foreach (GlobeLineGroup group in Groups)
                group.Forget();
            foreach (GlobeShapes shapes in Shapes)
            {
                shapes.Set(null);
                shapes.Hidden = false;
            }
            GlobeLanes.Forget();
            GlobeFront.Forget();
            Settle.Reset();
            (_zoomLogs, _hoverLogged) = (0, false);
        }

        // (The "Map perf" line) "globe lines 212/260 slots, 3,412 pts, renders 2, render 0.41 ms".
        public static string Perf()
        {
            int shown = 0, slots = 0, points = 0;
            foreach (GlobeLineGroup group in Groups)
            {
                shown += group.Shown;
                slots += group.Slots;
                points += group.Points;
            }
            foreach (GlobeShapes shapes in Shapes)
            {
                shown += shapes.Shown;
                slots += shapes.Slots;
                points += shapes.Points;
            }
            return $"globe lines {shown}/{slots} slots, {points.ToString("N0", CultureInfo.InvariantCulture)} pts, renders {Renders}, render {RenderTicks * 1000.0 / Stopwatch.Frequency:0.00} ms";
        }
    }

    // One group of our lines on the game's overlay (GlobeLines).
    internal sealed class GlobeLineGroup : MapRenderable
    {
        private const float Invisible = 1f / 255;
        // (Its log line at the first render with lines and when its counts change; at most this many a screen, the datums change at every sweep.)
        private const int MaxLogs = 12;
        private static readonly List<GeoPosition> NoPoints = new List<GeoPosition>();

        public readonly string Key;
        public readonly byte Layer;
        private readonly List<BakedLine> _lines = new List<BakedLine>();
        private readonly HashSet<BakedLine> _members = new HashSet<BakedLine>();
        private readonly List<bool> _kinds = new List<bool>();
        private readonly GlobeSlotLedger _ledger = new GlobeSlotLedger();
        private MapRenderContext _context;
        private int _loggedShown, _loggedDashed, _logs;

        // (GlobeLines.Perf) At the last render: lines shown, slots written, points handed over.
        public int Shown, Slots, Points;

        public GlobeLineGroup(string key, byte layer)
        {
            Key = key;
            Layer = layer;
        }

        public int Count => _lines.Count;

        internal void Add(BakedLine line)
        {
            if (!_members.Add(line))
                return;
            // (One that left and came back before the list was compacted is still in it.)
            if (!_leaving || !_lines.Contains(line))
                _lines.Add(line);
            MarkDirty();
        }

        // ((The first part)Leaving only marks: the list compacted once at the next render, not a List.Remove a line (a layer
        // taking off hundreds at once).)
        internal void Remove(BakedLine line)
        {
            if (!_members.Remove(line))
                return;
            _leaving = true;
            MarkDirty();
        }

        private bool _leaving;
        // (A render's walk up the tree: each parent's opacity times its own parents', 0 when collapsed, and whether the map was reached.)
        private readonly Dictionary<DependencyObject, (float Opacity, bool Reached)> _up = new Dictionary<DependencyObject, (float, bool)>();

        internal void Forget()
        {
            _lines.Clear();
            _members.Clear();
            _leaving = false;
            _logs = _loggedShown = _loggedDashed = 0;
            Shown = Slots = Points = 0;
            // (The next overlay's slots start from nothing.)
            _context = null;
            _ledger.Reset();
            MarkDirty();
        }

        protected override void Render(MapRenderContext ctx)
        {
            long start = Stopwatch.GetTimestamp();
            // (A new overlay: its slots start again.)
            if (!ReferenceEquals(ctx, _context))
            {
                _context = ctx;
                _ledger.Reset();
            }
            if (_leaving)
            {
                _lines.RemoveAll(l => !_members.Contains(l));
                _leaving = false;
            }
            _up.Clear();
            _kinds.Clear();
            foreach (BakedLine line in _lines)
                _kinds.Add(line.Area);
            int shown = 0, points = 0, dashed = 0;
            var (order, _) = _ledger.Walk(_kinds);
            foreach (int i in order)
            {
                BakedLine line = _lines[i];
                if (Write(ctx, line, _kinds[i], out int written, out bool dashes))
                {
                    shown++;
                    points += written;
                    if (dashes)
                        dashed++;
                }
            }
            // (The high-water mark: every slot ever opened beyond these, hidden with no points, each as the kind it had.)
            for (int spare = order.Length; spare < _ledger.HighWater; spare++)
            {
                MapSlot s = _ledger.IsPolygon(spare) ? ctx.Polygon(Layer) : ctx.Polyline(Layer);
                s.Visible(false).Pickable(false).Vertices(NoPoints);
            }
            (Shown, Slots, Points) = (shown, _ledger.HighWater, points);
            GlobeLines.Renders++;
            GlobeLines.RenderTicks += Stopwatch.GetTimestamp() - start;
            if ((shown != _loggedShown || dashed != _loggedDashed) && _logs < MaxLogs)
            {
                _logs++;
                (_loggedShown, _loggedDashed) = (shown, dashed);
                Plugin.Log.LogInfo($"Globe lines: {Key} handed to the game ({shown} lines shown of {_lines.Count}, {points.ToString("N0", CultureInfo.InvariantCulture)} points, {dashed} dashed, "
                                   + $"layer {Layer}; {_ledger.HighWater} slots){(_logs == MaxLogs ? "; its further changes not logged" : "")}.");
            }
        }

        // One line into the next slot; whether it is shown, and its points and dashes then.
        private bool Write(MapRenderContext ctx, BakedLine line, bool polygon, out int points, out bool dashed)
        {
            points = 0;
            dashed = false;
            byte layer = (byte)Math.Min(255, Layer + line.GlobeLayerOffset);
            MapSlot s = polygon ? ctx.Polygon(layer) : ctx.Polyline(layer);
            List<GeoPosition> along = line.GlobePoints;
            float opacity = along.Count >= 2 ? Opacity(line) : 0;
            Colour(line.Stroke, opacity, out NColor stroke, out float strokeAlpha);
            float fillAlpha = 0;
            NColor fill = default;
            if (polygon)
                Colour(line.Fill, opacity, out fill, out fillAlpha);
            if (strokeAlpha < Invisible && fillAlpha < Invisible)
            {
                s.Visible(false).Pickable(false).Vertices(GlobeLines.EmptyWhenHidden ? NoPoints : along);
                return false;
            }
            // (Day and night the same colour, as the flat map's: the game shades a line by the night only when its night colour differs.)
            // (Its width as wanted on screen, corrected for the renderer's fattening: GlobeLines.WidthScale.)
            MapStroke look = MapStroke.From(stroke, stroke, line.StrokeThickness * GlobeLines.WidthScale);
            look.A = look.NightA = strokeAlpha < Invisible ? 0 : strokeAlpha;
            if (GlobeLines.Dashes)
            {
                // (Its dash pattern parsed once, as it is set (BakedLine.DashUnits).) (In widths of the line as
                // set, not as handed over: lengths along a line come out as handed, only the width across is fattened (WidthScale).)
                float width = Math.Max(line.StrokeThickness, 1f);
                (look.DashLength, look.GapLength) = (line.DashUnits.Dash * width, line.DashUnits.Gap * width);
                look.RoundCaps = line.StrokeDashRoundCaps;
                dashed = look.GapLength > 0;
            }
            s.Visible(true).Pickable(false).Stroke(in look);
            if (polygon)
            {
                MapFill inside = MapFill.From(fill);
                inside.A = fillAlpha < Invisible ? 0 : fillAlpha;
                s.Fill(in inside);
            }
            s.Vertices(along);
            points = along.Count;
            return true;
        }

        // A brush's colour and its alpha with the brush's and the line's opacity (a brush not solid: none, as the game's own lines).
        private static void Colour(Brush brush, float opacity, out NColor colour, out float alpha)
        {
            if (brush is SolidColorBrush solid && opacity > 0)
            {
                colour = solid.Color;
                alpha = colour.A / 255f * solid.Opacity * opacity;
                return;
            }
            colour = default;
            alpha = 0;
        }

        // The line's opacity times every parent's up to the map (only here, at a render); 0 when it or one of them is collapsed or hidden, or
        // it is not under the map. Read here as set, not from IsVisible, which Noesis may bring up to date only at its next layout (a layer that
        // collapses or shows its root marks its group, GlobeLines.Restyle, and the render must see it then); IsVisible only should the walk
        // never reach the map, or with VisibleByTree off (then the walk only multiplies the opacities).
        // ((The first part)The parents' part is kept for the render (_up): the lines of one canvas walk it once.)
        private float Opacity(BakedLine line)
        {
            if (!GlobeLines.VisibleByTree && !line.IsVisible)
                return 0;
            if (GlobeLines.VisibleByTree && line.Visibility != Visibility.Visible)
                return 0;
            var (above, reached) = Up(VisualTreeHelper.GetParent(line));
            return reached || line.IsVisible ? line.Opacity * above : 0;
        }

        private (float Opacity, bool Reached) Up(DependencyObject at)
        {
            if (at == null)
                return (1, false);
            if (at is MapBase)
                return (1, true);
            if (_up.TryGetValue(at, out var known))
                return known;
            var (opacity, reached) = Up(VisualTreeHelper.GetParent(at));
            if (at is UIElement element)
                opacity = GlobeLines.VisibleByTree && element.Visibility != Visibility.Visible ? 0 : opacity * element.Opacity;
            _up[at] = (opacity, reached);
            return (opacity, reached);
        }
    }

    // ((Globe map, package 3, second part) One prepared shape for the game's renderer: its points (GlobeLines.Points), its look and
    // byte; made by GlobeLanes and GlobeFront when what they draw changes, never on a pan.
    internal sealed class GlobeShape
    {
        public List<GeoPosition> Points;
        public MapStroke Stroke;
        public MapFill Fill;
        public bool Polygon, Shown = true;
        public byte Layer;
    }

    // A source of prepared shapes on the game's overlay (the sea lanes, the front line, the borders, the corps outlines), with GlobeLineGroup's
    // rules: rendered only when Set or a switch marks it, polylines before polygons, a hidden shape (or the whole source Hidden) given no points,
    // every slot up to the high-water mark written, not pickable. Main thread only (Set marks it dirty).
    internal sealed class GlobeShapes : MapRenderable
    {
        private const float Invisible = 1f / 255;
        private const int MaxLogs = 12;
        private static readonly List<GeoPosition> NoPoints = new List<GeoPosition>();

        public readonly string Key;
        private List<GlobeShape> _shapes = new List<GlobeShape>();
        private readonly List<bool> _kinds = new List<bool>();
        private readonly GlobeSlotLedger _ledger = new GlobeSlotLedger();
        private MapRenderContext _context;
        private bool _hidden;
        private int _loggedShown = -1, _loggedPoints, _logs;

        // (GlobeLines.Perf) At the last render.
        public int Shown, Slots, Points;

        public GlobeShapes(string key) => Key = key;

        // The shapes to draw from now on (null: none); the list is the caller's to replace, never to change in place.
        public void Set(List<GlobeShape> shapes)
        {
            _shapes = shapes ?? new List<GlobeShape>();
            if (shapes == null)
                _logs = 0;
            MarkDirty();
        }

        // The whole source hidden (its layer collapsed, the test menu): its slots emptied, its shapes kept.
        public bool Hidden
        {
            get => _hidden;
            set
            {
                if (_hidden == value)
                    return;
                _hidden = value;
                MarkDirty();
            }
        }

        // (A restyle: the same shapes, their looks changed in place by the owner, e.g. a fade.)
        public void Restyle() => MarkDirty();

        protected override void Render(MapRenderContext ctx)
        {
            long start = Stopwatch.GetTimestamp();
            if (!ReferenceEquals(ctx, _context))
            {
                _context = ctx;
                _ledger.Reset();
            }
            List<GlobeShape> shapes = _shapes;
            _kinds.Clear();
            foreach (GlobeShape shape in shapes)
                _kinds.Add(shape.Polygon);
            int shown = 0, points = 0;
            var (order, _) = _ledger.Walk(_kinds);
            foreach (int i in order)
            {
                GlobeShape shape = shapes[i];
                MapSlot s = shape.Polygon ? ctx.Polygon(shape.Layer) : ctx.Polyline(shape.Layer);
                bool visible = !_hidden && shape.Shown && shape.Points != null && shape.Points.Count >= 2
                               && (shape.Stroke.A >= Invisible || shape.Polygon && shape.Fill.A >= Invisible);
                if (!visible)
                    s.Visible(false).Pickable(false).Vertices(GlobeLines.EmptyWhenHidden || shape.Points == null ? NoPoints : shape.Points);
                else
                {
                    // (The width as wanted on screen, corrected for the renderer's fattening (GlobeLines.WidthScale); the
                    // dashes' lengths as they are.)
                    MapStroke look = shape.Stroke;
                    look.Thickness *= GlobeLines.WidthScale;
                    s.Visible(true).Pickable(false).Stroke(in look);
                    if (shape.Polygon)
                        s.Fill(in shape.Fill);
                    s.Vertices(shape.Points);
                    shown++;
                    points += shape.Points.Count;
                }
            }
            for (int spare = order.Length; spare < _ledger.HighWater; spare++)
            {
                MapSlot s = _ledger.IsPolygon(spare) ? ctx.Polygon(MapLayer.Default) : ctx.Polyline(MapLayer.Default);
                s.Visible(false).Pickable(false).Vertices(NoPoints);
            }
            (Shown, Slots, Points) = (shown, _ledger.HighWater, points);
            GlobeLines.Renders++;
            GlobeLines.RenderTicks += Stopwatch.GetTimestamp() - start;
            // (Logged when the count shown or the points change by a tenth, at most MaxLogs a screen.)
            if ((shown != _loggedShown || Math.Abs(points - _loggedPoints) > _loggedPoints / 10) && _logs < MaxLogs)
            {
                _logs++;
                (_loggedShown, _loggedPoints) = (shown, points);
                Plugin.Log.LogInfo($"Globe lines: {Key} handed to the game ({shown} shown of {shapes.Count}, {points.ToString("N0", CultureInfo.InvariantCulture)} points; "
                                   + $"{_ledger.HighWater} slots){(_logs == MaxLogs ? "; its further changes not logged" : "")}.");
            }
        }
    }
}
