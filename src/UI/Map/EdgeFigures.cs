using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Color = Noesis.Color;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // ((Packages 3 to 5: the lat/long marks along the map limits) The theatre's degree figures
    // along its edge on the globe, back as the flat map drew them (its edge layer, removed with it at 8ab1d9a9), look F
    // (they were too big and prominent before): small grey figures (Core/Geo/TheatreEdge: 11 px, #9EA4AB with a dark halo 2.5 thick),
    // FigureGapPx outside the limit, one every 10°, every 30° under 6 px a degree; the latitudes beside the west and east edges, the longitudes
    // above the north edge and under the south one; across the date line in the Pacific (180° once, then degrees west). No ticks (look F had
    // none). The hairline itself is the game's own line (GlobeOutline).
    // Each figure a TextBlock in a game MapPanel of its own (as NameLayer's names), placed by the game's Latitude and Longitude properties (the
    // arrange reads their cached state on a pan; behind the horizon the game parks it itself) and standing off its point by its alignment and a
    // margin: a west figure right-aligned with the gap on its right, and so on. Outside means the screen's left, right, up and down, which on
    // the north-up globe is outward from the box wherever the edge is in view (open point 72). Made once as the layer is attached; which
    // set shows decided only when a zoom has settled (GlobeLines.FadePpd), figure by figure by its own edge's scale (TheatreEdge.Wanted); a pan collapses the figures wholly out of view, behind the horizon
    // or off the view (GlobeFraming.OutOfView, as NameLayer.Cull: only when the centre or the matrix changed, about 44 tests in the Pacific).
    // Not shown on the black map of a globe that could not be made (GlobeMap.Black).
    // THE SWITCHES: OnGlobe off, no figures (as before); CullOnPan off, every figure of the set shown, the game parking the far ones.
    internal sealed class EdgeFigures
    {
        internal const bool OnGlobe = true, CullOnPan = true;
        private const double MetresPerDegree = 111319.49079327358;
        // (Look F's colours, the flat edge layer's.)
        private static readonly Color Ink = Color.FromArgb(255, 0x9E, 0xA4, 0xAB), HaloInk = Color.FromArgb(255, 0x14, 0x16, 0x1A);
        // (A figure's reach from its point for the cull, screen pixels: the gap and "170°W" at a generous 0.65 em a character.)
        private static readonly double ReachPx = TheatreEdge.FigureGapPx + 5 * 0.65 * TheatreEdge.FigureSize;

        private sealed class Drawn
        {
            public TheatreEdge.Figure Figure;
            public MapPanel Panel;
            // In the set for the zoom; out of view after a pan; shown (the panel's state as set).
            public bool Wanted, Culled, Shown;
        }

        private readonly GeoBounds _bounds;
        private readonly List<Drawn> _drawn = new List<Drawn>();
        private Grid _root;
        private bool _hidden, _laid;
        private double _ppd = double.NaN;
        private double _cullLat = double.NaN, _cullLon;
        private Matrix _cullMatrix;
        private int _logs, _cullLogs;

        public EdgeFigures(GeoBounds bounds) => _bounds = bounds;

        // Under the units, as the names (attached right after them).
        public void Attach()
        {
            if (!OnGlobe || _bounds == null)
            {
                Plugin.Log.LogInfo("Edge figures: none (EdgeFigures.OnGlobe off, or no bounds).");
                return;
            }
            _root = new Grid { IsHitTestVisible = false };
            Brush ink = new SolidColorBrush(Ink), halo = new SolidColorBrush(HaloInk);
            float gap = (float)TheatreEdge.FigureGapPx;
            foreach (TheatreEdge.Figure figure in TheatreEdge.Figures(_bounds.latMin, _bounds.latMax, _bounds.lonMin, _bounds.lonMax))
            {
                var text = new TextBlock
                {
                    Text = figure.Text, Foreground = ink, Stroke = halo, StrokeThickness = 2.5f, FontSize = (float)TheatreEdge.FigureSize, IsHitTestVisible = false,
                    HorizontalAlignment = figure.Side == TheatreEdge.Side.West ? HorizontalAlignment.Right : figure.Side == TheatreEdge.Side.East ? HorizontalAlignment.Left : HorizontalAlignment.Center,
                    VerticalAlignment = figure.Side == TheatreEdge.Side.North ? VerticalAlignment.Bottom : figure.Side == TheatreEdge.Side.South ? VerticalAlignment.Top : VerticalAlignment.Center,
                    Margin = figure.Side == TheatreEdge.Side.West ? new Thickness(0, 0, gap, 0) : figure.Side == TheatreEdge.Side.East ? new Thickness(gap, 0, 0, 0)
                        : figure.Side == TheatreEdge.Side.North ? new Thickness(0, 0, 0, gap) : new Thickness(0, gap, 0, 0),
                };
                text.SetValue(MapPanel.LatitudeProperty, figure.Lat);
                text.SetValue(MapPanel.LongitudeProperty, GeoPoint.Lon180(figure.Lon));
                var panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false, Visibility = Visibility.Collapsed });
                panel.Children.Add(text);
                _root.Children.Add(panel);
                _drawn.Add(new Drawn { Figure = figure, Panel = panel });
            }
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _root);
            Plugin.Log.LogInfo($"Edge figures: {_drawn.Count} round the theatre ({_drawn.Count(d => d.Figure.Sparse)} of them far out), look F: "
                               + $"{TheatreEdge.FigureSize:0} px, {TheatreEdge.FigureGapPx:0} px outside the limit, every {TheatreEdge.DenseEvery:0}° "
                               + $"(every {TheatreEdge.SparseEvery:0}° under {TheatreEdge.SparseBelowPpd:0} px a degree), cull on a pan {(CullOnPan ? "on" : "OFF")}.");
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _drawn.Clear();
            (_hidden, _laid, _ppd, _cullLat, _logs, _cullLogs) = (false, false, double.NaN, double.NaN, 0, 0);
        }

        // Each frame: a bool read and the settled zoom's compare; the set chosen again only when a zoom has settled on the other side of
        // SparseBelowPpd; the cull only when the centre or the matrix changed.
        public void Frame(MapBase map)
        {
            if (_root == null || map == null)
                return;
            // (The black map: a flat projection, nothing of the sphere's.)
            bool hide = GlobeMap.Black || !(map.MapProjection is MapControl.OrthographicProjection);
            if (hide != _hidden)
            {
                _hidden = hide;
                _root.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
            }
            if (hide)
                return;
            double ppd = GlobeLines.FadePpd(map, map.ViewTransform.Scale * MetresPerDegree);
            if (ppd != _ppd)
            {
                _ppd = ppd;
                // (Each figure's set by its own edge's pixels a degree (TheatreEdge.Wanted): the longitudes along a
                // far-north edge go to 30° long before the latitudes do. Only here, once a zoom has settled.)
                bool changed = !_laid;
                foreach (Drawn d in _drawn)
                {
                    bool wanted = TheatreEdge.Wanted(d.Figure, ppd);
                    if (wanted != d.Wanted)
                    {
                        d.Wanted = wanted;
                        changed = true;
                    }
                }
                if (changed)
                {
                    _laid = true;
                    if (CullOnPan)
                        Cull(map, true);
                    Show();
                    if (_logs++ < 3)
                        Plugin.Log.LogInfo($"Edge figures: at {ppd:0.0} px a degree {_drawn.Count(d => d.Wanted)} of {_drawn.Count} in their edge's set "
                                           + $"({_drawn.Count(d => d.Shown)} shown).");
                    return;
                }
            }
            if (CullOnPan && _laid)
                Cull(map, false);
        }

        // Each figure out of view or not at the map's centre and matrix now (only when one changed, or `force`), then shown or collapsed.
        private void Cull(MapBase map, bool force)
        {
            MapControl.Location centre = map.MapProjection.Center;
            Matrix m = map.ViewTransform.MapToViewMatrix;
            if (!force && centre.Latitude == _cullLat && centre.Longitude == _cullLon && m == _cullMatrix)
                return;
            (_cullLat, _cullLon, _cullMatrix) = (centre.Latitude, centre.Longitude, m);
            double w = map.RenderSize.Width, h = map.RenderSize.Height, pxPerRadian = map.ViewTransform.Scale * GlobeFraming.EarthRadiusM;
            // (No size yet: nothing is out of view.)
            if (w <= 0 || h <= 0 || !(pxPerRadian > 0))
                return;
            var c = new GlobeFraming.Centre(centre.Latitude, centre.Longitude);
            double radius = ReachPx / pxPerRadian;
            int changed = 0;
            foreach (Drawn d in _drawn)
            {
                bool off = d.Wanted && GlobeFraming.OutOfView(c, d.Figure.Lat, d.Figure.Lon, radius, m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY, w, h);
                if (off != d.Culled)
                {
                    d.Culled = off;
                    changed++;
                }
            }
            if (changed == 0)
                return;
            Show();
            if (_cullLogs++ < 3)
                Plugin.Log.LogInfo($"Edge figures: {_drawn.Count(d => d.Wanted && d.Culled)} out of view collapsed, {_drawn.Count(d => d.Shown)} shown.");
        }

        // Each panel shown when in the zoom's set and in view; set only where it changes.
        private void Show()
        {
            foreach (Drawn d in _drawn)
            {
                bool show = d.Wanted && !d.Culled;
                if (show == d.Shown)
                    continue;
                d.Shown = show;
                d.Panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }
}
