using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework O4: the next passes' ground tracks with their swaths and times on the map) Under the fog, the satellites' coming
    // passes (Core/Intel/SatelliteWatch.ShownInto): each satellite's next pass, and its one after within 24 h, faint. A pass is its swath as a
    // band (its two edges, thin dashed lines half the swath either side, and a centre line) curving with the inclined orbit's ground track,
    // across the date line unbroken (the theatre's continuous longitudes drawn from the track's first point: GameGeo.PositionAlong), with a
    // label at its middle, "KH-11 14:20Z" (the time over the middle of its stretch over the theatre). The player's own satellites in the friendly
    // colour, the enemy's (with their warnings) in the hostile one. No fill: the game's filled map polygon is rebuilt at every pan, the baked
    // lines (BakedLine) only at a zoom; the band reads from its edges. Under the labels; hidden under the deployment scene and when the Options'
    // "Satellite passes" layer is off (ModOptions.ShowSatellites, off by default). The timetable is O6's (the Intelligence panel).
    // ((Performance rule) Each frame: one integer compared (SatelliteWatch.Revision: a new day's passes, a pass over); the lines and
    // labels made again only then, about thirty times a game day, into the layer's kept lists. Nothing allocated between.)
    internal sealed class SatelliteLayer
    {
        private readonly CampaignSim _sim;
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;
        private int _revision = -1;
        private readonly List<SatellitePass> _next = new List<SatellitePass>(), _later = new List<SatellitePass>();

        public SatelliteLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _revision = -1;
        }

        public void Refresh()
        {
            if (_root == null)
                return;
            Visibility shown = Hidden ? Visibility.Collapsed : Visibility.Visible;
            if (_root.Visibility != shown)
            {
                _root.Visibility = shown;
                // ((Globe map, package 3) Its lines on the globe looked at again: shown or hidden with the root.)
                GlobeLines.Restyle(GlobeLines.Intel);
            }
            MapBase map = _panel.ParentMap;
            if (map == null || Hidden)
                return;
            int revision = _sim.Satellites.Revision;
            if (revision == _revision)
                return;
            _revision = revision;
            _sim.Satellites.ShownInto(_next, _later);
            // ((Globe map, package 3) The old lines out of their globe group first (GlobeLines.LetGo).)
            GlobeLines.LetGo(_lines);
            _lines.Children.Clear();
            _panel.Children.Clear();
            Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
            // (The later ones first: the next passes drawn over them.)
            foreach (SatellitePass pass in _later)
                Draw(map, pass, pass.Player ? friendly : hostile, false);
            foreach (SatellitePass pass in _next)
                Draw(map, pass, pass.Player ? friendly : hostile, true);
        }

        // A pass's band, centre line and label: the next pass stronger, a later one faint.
        private void Draw(MapBase map, SatellitePass pass, Color colour, bool next)
        {
            var centre = new SolidColorBrush(Color.FromArgb(next ? (byte)170 : (byte)70, colour.R, colour.G, colour.B));
            var edge = new SolidColorBrush(Color.FromArgb(next ? (byte)110 : (byte)45, colour.R, colour.G, colour.B));
            GeoPoint from = pass.Track[0];
            Add(map, new BakedLine { Stroke = edge, StrokeThickness = 1f, StrokeDashArray = "6,4", IsHitTestVisible = false, Locations = Along(from, pass.Left) });
            Add(map, new BakedLine { Stroke = edge, StrokeThickness = 1f, StrokeDashArray = "6,4", IsHitTestVisible = false, Locations = Along(from, pass.Right) });
            Add(map, new BakedLine { Stroke = centre, StrokeThickness = next ? 1.5f : 1f, IsHitTestVisible = false, Locations = Along(from, pass.Track) });
            // (On the dark plate of the map's other labels (DatumLayer, AdmiraltyLayer): readable over the sea and the fog.)
            var label = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(next ? (byte)170 : (byte)110, 0x10, 0x14, 0x18)),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(4, 0, 4, 1),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Child = MapLabels.Sized(new TextBlock
                {
                    Text = Label(pass, _sim.State.Now),
                    FontWeight = next ? FontWeight.SemiBold : FontWeight.Normal,
                    Foreground = new SolidColorBrush(Color.FromArgb(next ? (byte)235 : (byte)140, colour.R, colour.G, colour.B)),
                }, next ? 11 : 10),
            };
            MapPanel.SetLocation(label, GameGeo.Location(pass.Label));
            _panel.Children.Add(label);
        }

        // ((O4) "KH-11 14:20Z", "+1d" for a later day: SatellitePass.LabelAt; redrawn at each new day, SatelliteWatch.Revision.)
        private static string Label(SatellitePass pass, System.DateTime now) => pass.LabelAt(now);

        private static List<GeoPosition> Along(GeoPoint from, List<GeoPoint> points)
        {
            var located = new List<GeoPosition>(points.Count);
            foreach (GeoPoint p in points)
                located.Add(GameGeo.PositionAlong(from, p));
            return located;
        }

        // ((Globe map, package 3) On the globe the game's own lines (GlobeLines' "intel" group: rendered again at a redraw only).)
        private void Add(MapBase map, BakedLine drawn)
        {
            MapBinding.Bind(drawn);
            drawn.GlobeGroup = GlobeLines.Intel;
            drawn.ParentMap = map;
            _lines.Children.Add(drawn);
        }
    }
}
