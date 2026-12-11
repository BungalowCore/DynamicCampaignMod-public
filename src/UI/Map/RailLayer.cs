using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeaPower;
using Color = Noesis.Color;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework I2/I3: thin track lines with cross-ties, nodes as small dots (cut ones red), a 'Rail' map-layer toggle,
    // from a zoom step in; the ports' spurs a short faint dashed line, only when zoomed in) The land war's rail on the campaign
    // map (Core/Sim/Fronts/LandRail):
    // - each track a thin line (one BakedLine: cheap to drag) under a wider dashed one whose short dashes read as the cross-ties; a ferry a
    //   dotted line, no ties; made once as the map comes up (audit L14; drawn once first shown);
    // - each node a small dot (a depot a small square), pale, red while cut by a strike; its tooltip LandRail.Describe (name, kind, holder,
    //   the hours to repair); a bend none. Coloured and described again only when a cut comes or goes or a cell changes hands, never a frame;
    // - each port's spur a short faint dashed line, from a second zoom step in (LandRail.SpurOpacity).
    // Faded in from LandRail.MapGonePpd, whole from MapFullPpd (a step in from the opening view); Options' "Rail" shows or hides it,
    // MapPerf.HideRail (the test menu) too. Under the front's counters and cities, over its line (FrontLayer owns it).
    internal sealed class RailLayer
    {
        private const double MetresPerDegree = 111319.49079327358;
        private const float DotSize = 5.5f, DepotSize = 6f;
        // ((First look at packages 3 to 5: the rail and sea supply lines were too thick; chosen from a picture at real pixel size: thin
        // lines, small ties) The lines' widths ON SCREEN (GlobeLines.WidthScale turns them into what the game's renderer gets;
        // before, the track 1.2 and the ties 4.5 were handed over as they were and drawn about 2 and 8.5 px wide): a 1 px track, ties about 4 px
        // across, about 1 px long, one every 10 px ("0.25 2.25" of the ties' 4 px width); a ferry's track as the track, dotted "1 3" as before;
        // a spur in proportion to the track as before (1 to 1.2). The track and the spurs are under the renderer's least width (1 handed over,
        // about 1 / WidthScale on screen): drawn at that width with their alpha lowered to the same ink (GlobeLines.ThinAlpha), so they read
        // thin. The fades, their thresholds and the spurs' faintness (LandRail.MapOpacity, SpurOpacity) are as they were.
        internal const float TrackPx = 1f, TiePx = 4f, SpurPx = 0.85f;
        internal const string TieDashes = "0.25 2.25", FerryDashes = "1 3", SpurDashes = "3 3";

        private static readonly SolidColorBrush TrackBrush = new SolidColorBrush(Color.FromArgb(Thinned(200, TrackPx), 0xC8, 0xC2, 0xB4)),
            TieBrush = new SolidColorBrush(Color.FromArgb(Thinned(150, TiePx), 0xC8, 0xC2, 0xB4)), SpurBrush = new SolidColorBrush(Color.FromArgb(Thinned(200, SpurPx), 0xC8, 0xC2, 0xB4)),
            NodeBrush = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE4, 0xDA)), CutBrush = new SolidColorBrush(Color.FromArgb(255, 0xE0, 0x48, 0x48)),
            Halo = new SolidColorBrush(Color.FromArgb(220, 0x14, 0x1A, 0x20));

        // An alpha lowered for a line thinner on screen than the renderer can draw (GlobeLines.ThinAlpha).
        private static byte Thinned(int alpha, float px) => (byte)Math.Round(alpha * GlobeLines.ThinAlpha(px));

        private readonly CampaignSim _sim;
        private Grid _root;
        private Canvas _tracks, _spurs;
        private MapPanel _nodes;
        private readonly List<(int Node, Shape Dot)> _dots = new List<(int, Shape)>();
        private bool _built;
        private double _ppd = double.NaN;
        private (int Cuts, int Owners, int Hour) _key = (-1, -1, -1);

        public RailLayer(CampaignSim sim) => _sim = sim;

        private LandRail Rail => _sim.Fronts?.Rail;

        // The layer's root, for FrontLayer to put among its own (null: no rail).
        public UIElement Root => _root;

        public void Attach()
        {
            if (Rail == null || !Rail.On)
                return;
            _tracks = new Canvas { IsHitTestVisible = false };
            _spurs = new Canvas { IsHitTestVisible = false };
            _nodes = MapBinding.Bind(new MapPanel());
            _root = new Grid { Visibility = Visibility.Collapsed };
            _root.Children.Add(_spurs);
            _root.Children.Add(_tracks);
            _root.Children.Add(_nodes);
            _built = false;
            _key = (-1, -1, -1);
            // ((Audit L14)Made now, under the load screen (in the tick the zoom first showed it before, 7-28 ms): the tracks are
            // given the map at the first refresh (GiveMap), and drawn once shown (BakedLine: nothing made while the root is collapsed).
            // The zoom still only shows or hides it. Failing, made when first shown, as before.)
            try
            {
                Build(null);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Rail on the map, made as the map comes up: {e.Message}; made when first shown.");
                _tracks.Children.Clear();
                _spurs.Children.Clear();
                _nodes.Children.Clear();
                _dots.Clear();
                _unmapped.Clear();
                _built = false;
            }
        }

        public void Detach()
        {
            _root = null;
            _tracks = _spurs = null;
            _nodes = null;
            _dots.Clear();
            _unmapped.Clear();
            _built = false;
            _ppd = double.NaN;
        }

        // A few times a second (FrontLayer.Refresh): shown or hidden by the option, made the first time it is shown, the dots coloured again
        // only when a cut or a holder changed (or the hour: a repair's hours in the tooltip).
        public void Refresh(MapBase map, bool hidden)
        {
            if (_root == null)
                return;
            if (map != null && _unmapped.Count > 0)
                GiveMap(map);
            if (hidden || map == null || MapPerf.HideRail || !Game.Session.ModOptions.Current.ShowRail)
            {
                // ((Globe map, package 3) Its globe group told too, should Noesis not raise IsVisibleChanged under a collapsed root (open point 40).)
                if (_root.Visibility != Visibility.Collapsed)
                    GlobeLines.Restyle(GlobeLines.Rail);
                _root.Visibility = Visibility.Collapsed;
                return;
            }
            Fade(map);
            if (_root.Visibility != Visibility.Visible)
                return;
            if (!_built)
                Build(map);
            var key = (Rail.CutVersion, _sim.Fronts.OwnerVersion, _sim.State.Now.Hour);
            if (key == _key)
                return;
            _key = key;
            long perf = MapPerf.Start();
            foreach (var (n, dot) in _dots)
            {
                dot.Fill = Rail.IsCut(n) ? CutBrush : NodeBrush;
                dot.ToolTip = Rail.Describe(n);
            }
            MapPerf.Add("rail nodes coloured", perf);
        }

        // (Each frame: FrontLayer.Frame) The fades as the zoom changes: set only when a step changes.
        public void Fade(MapBase map)
        {
            if (_root == null || map == null)
                return;
            // ((Globe map, package 3, second part: they fade in a few steps, adjusting just after each zoom ends) The
            // fades read the settled zoom step (GlobeLines.FadePpd), and the rail's lines are handed over again (Restyle) when their opacity
            // changes: once after a zoom.)
            double ppd = GlobeLines.FadePpd(map, Math.Abs(map.ViewTransform.MapToViewMatrix.M11) * MetresPerDegree);
            if (ppd != _ppd)
            {
                _ppd = ppd;
                double rail = LandRail.MapOpacity(ppd), spurs = LandRail.SpurOpacity(ppd);
                if ((float)rail != _tracks.Opacity || (float)spurs != _spurs.Opacity)
                    GlobeLines.Restyle(GlobeLines.Rail);
                _tracks.Opacity = _nodes.Opacity = (float)rail;
                _spurs.Opacity = (float)spurs;
                Visibility spursShown = spurs > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (_spurs.Visibility != spursShown)
                    _spurs.Visibility = spursShown;
            }
            Visibility shown = _tracks.Opacity > 0 && !MapPerf.HideRail && Game.Session.ModOptions.Current.ShowRail ? Visibility.Visible : Visibility.Collapsed;
            if (_root.Visibility != shown)
            {
                _root.Visibility = shown;
                // ((Globe map, package 3) Its globe group told once, shown or hidden.)
                GlobeLines.Restyle(GlobeLines.Rail);
            }
        }

        private void Build(MapBase map)
        {
            _built = true;
            LandRail rail = Rail;
            long perf = MapPerf.Start();
            foreach (LandRail.Track ferry in rail.Tracks)
                if (ferry.Ferry)
                    Add(_tracks, map, new BakedLine { Stroke = TrackBrush, StrokeThickness = TrackPx, StrokeDashArray = FerryDashes, IsHitTestVisible = false, Locations = Along(rail.TrackLine(ferry)) });
            foreach (List<GeoPoint> line in rail.DrawnLines())
            {
                List<GeoPosition> along = Along(line);
                Add(_tracks, map, new BakedLine { Stroke = TrackBrush, StrokeThickness = TrackPx, IsHitTestVisible = false, Locations = along });
                // (The cross-ties: a wider line's short dashes, across the track.)
                Add(_tracks, map, new BakedLine { Stroke = TieBrush, StrokeThickness = TiePx, StrokeDashArray = TieDashes, IsHitTestVisible = false, Locations = along });
            }
            foreach (LandRail.Spur spur in rail.Spurs)
            {
                BaseDefinition b = _sim.State.Base(spur.BaseId);
                if (b == null)
                    continue;
                var from = new GeoPoint(b.lat, b.lon);
                Add(_spurs, map, new BakedLine
                {
                    Stroke = SpurBrush, StrokeThickness = SpurPx, StrokeDashArray = SpurDashes, IsHitTestVisible = false,
                    Locations = new List<GeoPosition> { GameGeo.Unwrapped(b.lat, GeoPoint.Lon180(b.lon)), GameGeo.PositionAlong(from, rail.NodePlace(spur.Node)) },
                });
            }
            for (int n = 0; n < rail.Nodes.Count; n++)
            {
                RailNodeDefinition node = rail.Nodes[n];
                if (node.bend || rail.NodeCell[n] < 0)
                    continue;
                Shape dot = node.kind == RailNodeDefinition.Depot
                    ? new Rectangle { Width = DepotSize, Height = DepotSize }
                    : new Ellipse { Width = DotSize, Height = DotSize };
                dot.Fill = NodeBrush;
                dot.Stroke = Halo;
                dot.StrokeThickness = 1f;
                dot.HorizontalAlignment = HorizontalAlignment.Center;
                dot.VerticalAlignment = VerticalAlignment.Center;
                MapPanel.SetLocation(dot, GameGeo.Location(rail.NodePlace(n)));
                _nodes.Children.Add(dot);
                _dots.Add((n, dot));
            }
            MapPerf.Add("rail built", perf);
            Plugin.Log.LogInfo($"Rail on the globe: track {TrackPx:0.##} px on screen (alpha x{GlobeLines.ThinAlpha(TrackPx):0.##}), ties {TiePx:0.##} px across \"{TieDashes}\", "
                               + $"spurs {SpurPx:0.##} px (alpha x{GlobeLines.ThinAlpha(SpurPx):0.##}); widths handed x{GlobeLines.WidthScale:0.##}.");
        }

        // (`map` null as the map comes up, Attach: given at the first refresh that has it, Refresh.)
        // ((Globe map, package 3) On the globe each line is the game's own (GlobeLines' "rail" group: made once, rendered once).)
        private void Add(Canvas canvas, MapBase map, BakedLine line)
        {
            MapBinding.Bind(line);
            line.GlobeGroup = GlobeLines.Rail;
            if (map != null)
                line.ParentMap = map;
            else
                _unmapped.Add(line);
            canvas.Children.Add(line);
        }

        // ((Audit L14)The lines made before the map was known: each given it once (nothing drawn while collapsed, BakedLine).)
        private readonly List<BakedLine> _unmapped = new List<BakedLine>();

        private void GiveMap(MapBase map)
        {
            foreach (BakedLine line in _unmapped)
                if (line.ParentMap == null)
                    line.ParentMap = map;
            _unmapped.Clear();
        }

        // A track's points in continuous longitudes from the first (no jump at the date line).
        private static List<GeoPosition> Along(List<GeoPoint> line)
        {
            GeoPoint from = line[0];
            var along = new List<GeoPosition> { GameGeo.Unwrapped(from.Lat, GeoPoint.Lon180(from.Lon)) };
            for (int i = 1; i < line.Count; i++)
                along.Add(GameGeo.PositionAlong(from, line[i]));
            return along;
        }
    }
}
