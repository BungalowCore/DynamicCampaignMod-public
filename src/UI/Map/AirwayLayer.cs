using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Color = Noesis.Color;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (0.25.1 TEST G7: a test-menu toggle "Show airways") The campaign's civil airways (campaign.json traffic.airways, as
    // Core/Sim/AirTraffic reads them) on the map, for testing only, nothing of it in the sim; on for the session only (Shown, the F7 menu):
    // - each airway's line, thin, its name and weight at its middle (0.25.1 TEST 3: none suspended any more, all alike);
    // - where airliners may appear round it: a faint band AirTraffic.AirwayWidthNm either side (where its traffic is e^-1 of the line's,
    //   the Gaussian's width) and a stronger one half as wide; fainter still, AirTraffic.NearAirwayNm either side: a battle centred within it
    //   gets the airways' floor of traffic.
    // Each line and band handed to the game's line renderer (GlobeLines' "airway" group). Nothing made nor drawn while off.
    internal sealed class AirwayLayer
    {
        public static bool Shown;

        private static readonly SolidColorBrush LineBrush = new SolidColorBrush(Color.FromArgb(230, 0x9F, 0xD8, 0xFF)),
            InnerBrush = new SolidColorBrush(Color.FromArgb(34, 0x9F, 0xD8, 0xFF)), CorridorBrush = new SolidColorBrush(Color.FromArgb(26, 0x9F, 0xD8, 0xFF)),
            ReachBrush = new SolidColorBrush(Color.FromArgb(12, 0xFF, 0xFF, 0xFF)),
            Text = new SolidColorBrush(Color.FromArgb(255, 0xCF, 0xEA, 0xFF)), Halo = new SolidColorBrush(Color.FromArgb(255, 0x1C, 0x25, 0x30));

        private readonly CampaignSim _sim;
        private Grid _root;
        private Canvas _bands, _lines;
        private MapPanel _labels;
        private bool _built;

        public AirwayLayer(CampaignSim sim) => _sim = sim;

        // Hidden under the deployment scene, as the lanes.
        public bool Hidden { get; set; }

        private MapBase Map => _labels?.ParentMap;

        public void Attach()
        {
            _bands = new Canvas { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _labels = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root = new Grid { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            _root.Children.Add(_bands);
            _root.Children.Add(_lines);
            _root.Children.Add(_labels);
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _root);
            _built = false;
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _labels = null;
            _built = false;
        }

        // A few times a second: made when turned on, taken off when off.
        public void Refresh()
        {
            if (_root == null)
                return;
            MapBase map = Map;
            if (!Shown || Hidden || map == null)
            {
                if (_built && !Shown)
                    Clear();
                if (_root.Visibility != Visibility.Collapsed)
                    GlobeLines.Restyle(GlobeLines.Airways);
                _root.Visibility = Visibility.Collapsed;
                return;
            }
            if (_root.Visibility != Visibility.Visible)
                GlobeLines.Restyle(GlobeLines.Airways);
            _root.Visibility = Visibility.Visible;
            if (!_built)
                Build(map);
        }

        private void Clear()
        {
            _bands.Children.Clear();
            _lines.Children.Clear();
            _labels.Children.Clear();
            _built = false;
        }

        // ((Globe map, package 3) The bands as boxes in degrees, each a filled polygon of the game's (GlobeLines.AirwayBands off:
        // none), made once, never again on a zoom; the centrelines its lines; GlobeLines' "airway" group.)
        private void Build(MapBase map)
        {
            Clear();
            _built = true;
            foreach (ShippingLane way in _sim.State.Definition.traffic?.airways ?? new List<ShippingLane>())
            {
                if (way.points == null || way.points.Count < 2)
                    continue;
                List<GeoPoint> points = way.points.Select(p => new GeoPoint(p[0], p[1])).ToList();
                if (GlobeLines.AirwayBands)
                    for (int i = 1; i < points.Count; i++)
                    {
                        GlobeBand(map, points[i - 1], points[i], AirTraffic.NearAirwayNm, ReachBrush);
                        GlobeBand(map, points[i - 1], points[i], AirTraffic.AirwayWidthNm, CorridorBrush);
                        GlobeBand(map, points[i - 1], points[i], AirTraffic.AirwayWidthNm / 2, InnerBrush);
                    }
                // ((0.25.1 TEST 3) No airway is suspended any more: all drawn alike.)
                var line = MapBinding.Bind(new BakedLine
                {
                    Stroke = LineBrush, StrokeThickness = 1.2f, IsHitTestVisible = false, Locations = Along(points),
                    GlobeGroup = GlobeLines.Airways,
                });
                line.ParentMap = map;
                _lines.Children.Add(line);
                var label = new TextBlock
                {
                    Text = (way.name ?? "airway") + $" · {way.weight:0.#}", FontSize = 11, Foreground = Text,
                    Stroke = Halo, StrokeThickness = 3, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                };
                MapPanel.SetLocation(label, GameGeo.Location(Middle(points)));
                _labels.Children.Add(label);
            }
        }

        // ((Globe map, package 3) A band on the globe: the box `halfNm` either side of the leg a-b (GlobePath.Band), filled, no edge.)
        private void GlobeBand(MapBase map, GeoPoint a, GeoPoint b, double halfNm, Brush brush)
        {
            var (lat, lon) = GlobePath.Band(a, b, halfNm);
            var outline = new List<GeoPosition>(lat.Length);
            for (int i = 0; i < lat.Length; i++)
                outline.Add(GameGeo.Unwrapped(lat[i], lon[i]));
            var band = MapBinding.Bind(new BakedLine { Area = true, Fill = brush, IsHitTestVisible = false, Locations = outline, GlobeGroup = GlobeLines.Airways });
            band.ParentMap = map;
            _bands.Children.Add(band);
        }

        // The point halfway along a line.
        private static GeoPoint Middle(List<GeoPoint> points)
        {
            double total = 0;
            for (int i = 1; i < points.Count; i++)
                total += GeoPoint.DistanceNm(points[i - 1], points[i]);
            double gone = 0;
            for (int i = 1; i < points.Count; i++)
            {
                double leg = GeoPoint.DistanceNm(points[i - 1], points[i]);
                if (gone + leg >= total / 2 && leg > 0)
                {
                    double t = (total / 2 - gone) / leg;
                    return new GeoPoint(points[i - 1].Lat + (points[i].Lat - points[i - 1].Lat) * t, points[i - 1].Lon + GeoPoint.Lon180(points[i].Lon - points[i - 1].Lon) * t);
                }
                gone += leg;
            }
            return points[0];
        }

        // A line given from its first point on (continuous longitudes: no jump at the date line).
        private static List<GeoPosition> Along(List<GeoPoint> points)
        {
            double lon = GeoPoint.Lon180(points[0].Lon);
            var list = new List<GeoPosition>(points.Count) { GameGeo.Unwrapped(points[0].Lat, lon) };
            for (int i = 1; i < points.Count; i++)
            {
                lon += GeoPoint.Lon180(points[i].Lon - points[i - 1].Lon);
                list.Add(GameGeo.Unwrapped(points[i].Lat, lon));
            }
            return list;
        }
    }
}
