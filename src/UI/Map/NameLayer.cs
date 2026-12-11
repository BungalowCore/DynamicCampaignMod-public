using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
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
    // ((F13) The names on the campaign map (Core/Data/MapNames: a file per theatre): the
    // waters' in the game's own font (inherited: Roboto) in blue italics, letter-spaced and curved along the water, sized by its kind (ocean
    // > sea > gulf > bay, strait); the countries' in muted dark spaced capitals. Each fades in and out with the zoom (MapNameStyle.Opacity:
    // its kind's band, and a water's name only once it fits its water). For a campaign that opted in (MapNamesDefinition.For), in place of
    // the game's white labels (campaign.json "labels", still written to map_labels.ini: taken off the map only once these are attached, so a
    // campaign whose names fail keeps them); the bases' labels are the game's, unchanged. Above the fog, under the weather, the lanes, the
    // bases and the units.
    // ((Rework Q4.5) At the Options' label size: the letters and their spacing scaled together, so nothing overlaps; a water's name still waits until it
    // fits its water. Their fades otherwise stay.)
    // ((Globe map, package 4; place names curved, as on the flat map) One game MapPanel per name, all in one Grid
    // (under the bases), one child per letter: a small Border (centred on its point: MapPanel places a child by its alignment) carrying the
    // letter's place and its baseline's bearing (MapPanel.SetBearing: the game turns it to the screen on every arrange and parks the far side
    // itself), the letter inside it turned by a fixed -90 (the game's convention draws an element pointing up). Laid out (Core/Data/MapNameStyle
    // .PlaneCurve, then Curve and Lay, then FromPlane) only when a zoom has settled, the label size changed or the screen opened; a pan lays
    // nothing out (the game moves and turns the letters). During a zoom the letters stay at their places, so their gaps open on a zoom in and
    // close on a zoom out until it settles. A hidden or faded-out name collapses its panel.
    // THE SWITCHES: OnGlobe off, no names (as before package 4); GameBearing off, each letter keeps the angle it had at layout (no turning
    // with the globe); Straight on, one upright word per name at its middle (74 elements at most) instead of the curved letters.
    internal sealed class NameLayer
    {
        private const float SettleSeconds = 0.25f;
        private const double MetresPerDegree = 111319.49079327358;
        internal const bool OnGlobe = true, GameBearing = true, Straight = false;
        // ((Package 4: the globe names must not add work on every pan frame) A name wholly out of view after a pan (its middle
        // and radius behind the horizon or off the view: Core/Geo/GlobeFraming.OutOfView) has its panel collapsed, so the game arranges none of
        // its letters while the globe turns; looked at only when the centre or the matrix changed. Off: every laid-out name stays shown.
        internal const bool CullOnPan = true;

        private sealed class Drawn
        {
            public MapName Name;
            // Its letters' (or, Straight, its one word's) widths and height, measured once in the map.
            public double[] Widths;
            public double Height;
            public bool Measured;
            public double Size;
            // The name's panel, its letters' wrappers and letters (or its one word: Straight), shown.
            public MapPanel Panel;
            public Border[] Wrappers;
            public TextBlock[] GlobeLetters;
            public bool GlobeShown;
            // ((Package 4)Its middle and its radius on the sphere (radians, letters included) at the last layout, and
            // whether a pan has put it wholly out of view (behind the horizon or off the view): its panel then collapsed, never arranged.)
            public double MidLat, MidLonLaid, Radius;
            public bool Culled;
        }

        private readonly CampaignDefinition _definition;
        private readonly List<Drawn> _drawn = new List<Drawn>();
        private Matrix _lastMatrix;
        private double _seenScale;
        private float _zoomSince;
        private bool _zooming;
        private int _remeasures;
        private float _factor;

        public NameLayer(CampaignDefinition definition) => _definition = definition;

        // The names for a campaign, or null (none: the campaign's "labels" stay the game's).
        public static MapNamesDefinition NamesOf(CampaignDefinition definition)
        {
            try
            {
                return definition?.FilePath == null ? null : MapNamesDefinition.For(definition);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Map names not read ({e.Message}): the campaign's own labels are drawn.");
                return null;
            }
        }

        public void Attach()
        {
            MapNamesDefinition names = NamesOf(_definition);
            if (names == null || names.names.Count == 0)
                return;
            (_sea, _land) = (BrushOf(names.seaColour), BrushOf(names.landColour));
            _factor = MapLabels.Factor;
            _drawn.Clear();
            foreach (MapName name in names.names)
                _drawn.Add(new Drawn { Name = name, Size = name.size ?? MapNameStyle.Of(name.kind).Size });
            BuildGlobe();
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            // Under the units (before the campaign map's own layer), as the other layers: attached right after the fog, so above it and
            // under the weather, the lanes and the bases, attached after.
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _globeRoot);
            int labels = ClearGameLabels();
            Plugin.Log.LogInfo($"Map names: {_drawn.Count} from {names.FilePath} ({_drawn.Sum(d => d.GlobeLetters.Length)} {(Straight ? "words" : "letters")}); {labels} game labels taken off.");
        }

        // Ours up: the game's white labels off the map (they come back with the campaign's next load, and stay for a campaign whose names
        // fail); looked at again each frame, should the game load them after us. The number taken off.
        private static int ClearGameLabels()
        {
            try
            {
                var labels = Singleton<CampaignMain>.Instance.mapLabels;
                int count = labels.Count;
                if (count > 0)
                    labels.Clear();
                return count;
            }
            catch (Exception e)
            {
                if (!_clearFailed)
                    Plugin.Log.LogWarning($"Map names: the game's labels not taken off ({e.Message}).");
                _clearFailed = true;
                return 0;
            }
        }

        private static bool _clearFailed;

        public void Detach()
        {
            if (_globeRoot != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_globeRoot);
            _globeRoot = null;
            _globeLaid = false;
            _globeLogs = 0;
            _perfHidden = false;
            _drawn.Clear();
        }

        // Each frame: nothing while the map stands still; a zoom waited out, then laid out once.
        private bool _perfHidden;

        public void Frame(MapBase map)
        {
            if (_globeRoot == null || map == null)
                return;
            // ((0.25.1 TEST 3) The test menu's "Perf test: hide the names" (MapPerf): none drawn; laid out again once shown.)
            if (MapPerf.HideNames != _perfHidden)
            {
                _perfHidden = MapPerf.HideNames;
                if (_perfHidden)
                    _globeRoot.Visibility = Visibility.Collapsed;
                _globeLaid = false;
            }
            if (_perfHidden)
                return;
            // ((Rework Q4.5) The Options' label size changed: every letter at its new size, laid out again.)
            if (MapLabels.Factor != _factor)
            {
                _factor = MapLabels.Factor;
                foreach (Drawn d in _drawn)
                {
                    foreach (TextBlock letter in d.GlobeLetters)
                        letter.FontSize = (float)(d.Size * _factor);
                    d.Measured = false;
                }
                _globeLaid = false;
            }
            if (!_clearFailed && Singleton<CampaignMain>.InstanceExists() && Singleton<CampaignMain>.Instance.mapLabels.Count > 0)
                ClearGameLabels();
            GlobeFrame(map);
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // ((Globe map, package 4) The names on the globe.

        private Grid _globeRoot;
        private Brush _sea, _land;
        private bool _globeLaid;
        private int _globeLogs;

        // Each frame: nothing while the view's matrix stands still (a pan leaves it as it was: the game moves the letters); a zoom waited out,
        // then laid out once.
        private void GlobeFrame(MapBase map)
        {
            if (!OnGlobe)
            {
                if (!_offLogged)
                    Plugin.Log.LogInfo("Map names on the globe: none (NameLayer.OnGlobe off).");
                _offLogged = true;
                return;
            }
            if (_globeRoot.Visibility != Visibility.Visible)
                _globeRoot.Visibility = Visibility.Visible;
            Matrix m = map.ViewTransform.MapToViewMatrix;
            // ((Package 4)A pan turns the globe: the names wholly out of view collapsed, those come back shown; only when the
            // centre or the matrix changed, about 74 tests, nothing while the map stands still.)
            MapControl.Location centre = map.MapProjection.Center;
            if (CullOnPan && _globeLaid && (centre.Latitude != _cullLat || centre.Longitude != _cullLon || m != _cullMatrix))
                Cull(map, m, centre);
            if (m == _lastMatrix && !_zooming && _globeLaid)
                return;
            _lastMatrix = m;
            if (!_globeLaid)
            {
                LayGlobe(map);
                return;
            }
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!_zooming)
                (_zooming, _zoomSince, _seenScale) = (true, now, m.M11);
            else if (m.M11 != _seenScale)
                // ((Package 4)Timed from the scale's last change: laid out once the zoom has stopped.)
                (_seenScale, _zoomSince) = (m.M11, now);
            // (A real hold: one still frame between two slow notches of the wheel is not a zoom that has stopped (the game's
            // zoom animation is 0.1 s); every notch would lay out up to 760 letters.)
            else if (now - _zoomSince >= SettleSeconds)
                LayGlobe(map);
        }

        private bool _offLogged;
        private double _cullLat = double.NaN, _cullLon;
        private Matrix _cullMatrix;
        private int _cullLogs;

        // Each laid-out name out of view or not at the map's centre and matrix now; its panel shown only when laid out and in view.
        private void Cull(MapBase map, Matrix m, MapControl.Location centre)
        {
            // ((Package 5) The sphere's test: none on the black map's flat projection of a globe that could not be made.)
            if (!(map.MapProjection is MapControl.OrthographicProjection))
                return;
            (_cullLat, _cullLon, _cullMatrix) = (centre.Latitude, centre.Longitude, m);
            var c = new GlobeFraming.Centre(centre.Latitude, centre.Longitude);
            double w = map.RenderSize.Width, h = map.RenderSize.Height;
            // (No size yet: nothing is out of view (every name off the origin would be hidden until the next pan).)
            if (w <= 0 || h <= 0)
                return;
            int culled = 0, shown = 0, changed = 0;
            foreach (Drawn d in _drawn)
            {
                if (!d.GlobeShown)
                    continue;
                bool off = GlobeFraming.OutOfView(c, d.MidLat, d.MidLonLaid, d.Radius, m.M11, m.M12, m.M21, m.M22, m.OffsetX, m.OffsetY, w, h);
                if (off != d.Culled)
                {
                    d.Culled = off;
                    d.Panel.Visibility = off ? Visibility.Collapsed : Visibility.Visible;
                    changed++;
                }
                if (off)
                    culled++;
                else
                    shown++;
            }
            if (changed > 0 && _cullLogs++ < 5)
                Plugin.Log.LogInfo($"Map names on the globe: {culled} names out of view collapsed, {shown} shown ({_drawn.Sum(d => d.GlobeShown && !d.Culled ? d.Wrappers.Length : 0)} letters arranged on a pan).");
        }

        // The panels, wrappers and letters, once, as the layer is attached; laid out at the first frame (the panels have inherited the map's
        // font by then: Measure).
        private void BuildGlobe()
        {
            _globeRoot = new Grid { IsHitTestVisible = false };
            foreach (Drawn d in _drawn)
            {
                MapNameStyle.Style style = MapNameStyle.Of(d.Name.kind);
                string text = d.Name.IsWater ? d.Name.name : d.Name.name.ToUpperInvariant();
                d.Panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false, Visibility = Visibility.Collapsed });
                int count = Straight ? 1 : text.Length;
                d.GlobeLetters = new TextBlock[count];
                d.Wrappers = new Border[count];
                for (int i = 0; i < count; i++)
                {
                    d.GlobeLetters[i] = new TextBlock
                    {
                        Text = Straight ? text : text[i].ToString(), FontSize = (float)(d.Size * _factor), Foreground = d.Name.IsWater ? _sea : _land,
                        FontStyle = d.Name.IsWater ? FontStyle.Italic : FontStyle.Normal, IsHitTestVisible = false,
                        // (Straight: letter-spaced as the curved name would be, upright.)
                        CharacterSpacing = Straight ? (int)Math.Round(style.Spacing * 1000) : 0,
                        RenderTransformOrigin = new Point(0.5f, 0.5f), RenderTransform = Straight ? null : new RotateTransform { Angle = -90 },
                    };
                    d.Wrappers[i] = new Border
                    {
                        Child = d.GlobeLetters[i], IsHitTestVisible = false, RenderTransformOrigin = new Point(0.5f, 0.5f),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    };
                    d.Panel.Children.Add(d.Wrappers[i]);
                }
                d.GlobeShown = false;
                _globeRoot.Children.Add(d.Panel);
            }
            _globeLaid = false;
        }

        // Every name's opacity for the zoom (pixels a degree at the view's scale: on the globe, true at the centre, squeezed towards the limb by
        // the projection itself), and the letters of those shown laid out in their plane and put back on the sphere.
        private void LayGlobe(MapBase map)
        {
            long start = MapPerf.Start();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            _lastMatrix = map.ViewTransform.MapToViewMatrix;
            _zooming = false;
            _globeLaid = true;
            // (The view's Scale, not the matrix's M11: that carries the heading's cosine.)
            double scale = map.ViewTransform.Scale, ppd = scale * MetresPerDegree, pxPerRadian = scale * GlobeFraming.EarthRadiusM;
            int shown = 0, letters = 0;
            foreach (Drawn d in _drawn)
            {
                MapNameStyle.Style style = MapNameStyle.Of(d.Name.kind);
                double size = d.Size * _factor;
                // (Straight: the word's own width already carries its spacing.)
                double spacing = Straight ? 0 : size * style.Spacing;
                if (MapNameStyle.Opacity(d.Name, ppd, 10) <= 0 || d.Name.curve.Count == 0)
                {
                    HideGlobe(d);
                    continue;
                }
                if (!d.Measured)
                    Measure(d, size);
                List<(double X, double Y)> curve = MapNameStyle.Curve(MapNameStyle.PlaneCurve(d.Name.curve, pxPerRadian, out double midLat, out double midLon));
                double textWidth = d.Widths.Sum() + spacing * Math.Max(0, d.Widths.Length - 1);
                double opacity = MapNameStyle.Opacity(d.Name, ppd, textWidth > 0 ? MapNameStyle.Length(curve) / textWidth : 0);
                if (opacity <= 0.01)
                {
                    HideGlobe(d);
                    continue;
                }
                // ((Package 4)Its middle and radius for the pan's cull: half the text and a letter's height round its middle in
                // Straight, else the farthest letter and a letter's size more.)
                (d.MidLat, d.MidLonLaid) = (midLat, midLon);
                double pad = (d.Height + (Straight ? size * 0.55 : d.Widths.Length > 0 ? d.Widths.Max() : size)) / pxPerRadian;
                if (Straight)
                {
                    Place(d.Wrappers[0], midLat, midLon);
                    d.Radius = textWidth / 2 / pxPerRadian + pad;
                }
                else
                {
                    List<(double X, double Y, double AngleDeg)> laid = MapNameStyle.Lay(curve, d.Widths, spacing);
                    List<(double Lat, double Lon, double BearingDeg)> placed = MapNameStyle.FromPlane(laid, midLat, midLon, pxPerRadian);
                    d.Radius = pad;
                    for (int i = 0; i < d.Wrappers.Length; i++)
                    {
                        Border wrapper = d.Wrappers[i];
                        Place(wrapper, placed[i].Lat, placed[i].Lon);
                        d.Radius = Math.Max(d.Radius, GlobeFraming.Distance(midLat, midLon, placed[i].Lat, placed[i].Lon) + pad);
                        // (The game turns the wrapper to the screen's angle of the baseline's bearing; GameBearing off: the angle at layout,
                        // the inner -90 undone, never turned again.)
                        if (GameBearing)
                            MapPanel.SetBearing(wrapper, placed[i].BearingDeg);
                        else if (wrapper.RenderTransform is RotateTransform turn)
                            turn.Angle = (float)(laid[i].AngleDeg + 90);
                        else
                            wrapper.RenderTransform = new RotateTransform { Angle = (float)(laid[i].AngleDeg + 90) };
                    }
                    letters += d.Wrappers.Length;
                }
                d.Panel.Opacity = (float)opacity;
                // (Shown unless the cull below finds it out of view.)
                if (!d.GlobeShown || d.Culled)
                    d.Panel.Visibility = Visibility.Visible;
                d.GlobeShown = true;
                d.Culled = false;
                shown++;
            }
            // ((Package 4)The laid-out names against the view at once, not a pan late.)
            if (CullOnPan)
                Cull(map, map.ViewTransform.MapToViewMatrix, map.MapProjection.Center);
            // (Letters not measured yet, the map just shown: laid out again next frame, a few times at most.)
            if (_drawn.Any(d => d.GlobeShown && !d.Measured) && _remeasures++ < 30)
                _globeLaid = false;
            MapPerf.Add("names laid out", start);
            if (_globeLogs++ < 3)
                Plugin.Log.LogInfo($"Map names on the globe: {_drawn.Count} names, {_drawn.Sum(d => d.GlobeLetters?.Length ?? 0)} {(Straight ? "words (Straight)" : "letters")}, "
                                   + $"a panel per name; laid out at {ppd:0.0} px a degree in {clock.Elapsed.TotalMilliseconds:0.0} ms ({shown} names, {letters} letters shown); "
                                   + $"bearings {(Straight ? "none (upright)" : GameBearing ? "by the game" : "fixed at layout (GameBearing off)")}.");
        }

        private static void HideGlobe(Drawn d)
        {
            if (d.GlobeShown && !d.Culled)
                d.Panel.Visibility = Visibility.Collapsed;
            d.GlobeShown = false;
            d.Culled = false;
        }

        // ((Package 4)A letter's place by the game's Latitude and Longitude properties, not its Location: their
        // change handlers fill the panel's cached state (MapPanel.LatitudeChanged / LongitudeChanged), which ArrangeOverride reads directly on
        // every pan frame instead of looking up the Position and Location properties for each child.)
        private static void Place(FrameworkElement element, double lat, double lon)
        {
            element.SetValue(MapPanel.LatitudeProperty, lat);
            element.SetValue(MapPanel.LongitudeProperty, GeoPoint.Lon180(lon));
        }

        // Each letter's (Straight: the word's) width, measured once where it is in the map (the font inherited from it); a space or a letter
        // not measured yet: by the size.
        private static void Measure(Drawn d, double size)
        {
            TextBlock[] letters = d.GlobeLetters;
            d.Widths = new double[letters.Length];
            double height = 0;
            bool all = true;
            for (int i = 0; i < letters.Length; i++)
            {
                letters[i].Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
                Size desired = letters[i].DesiredSize;
                bool space = letters[i].Text == " ";
                if (desired.Width <= 0 && !space)
                    all = false;
                d.Widths[i] = desired.Width > 0 ? desired.Width : size * (space ? 0.3 : 0.55) * letters[i].Text.Length;
                height = Math.Max(height, desired.Height);
            }
            d.Height = height > 0 ? height : size * 1.2;
            d.Measured = all;
        }

        private static Brush BrushOf(string colour)
        {
            var c = MapNamesDefinition.ColourOf(colour) ?? (0xE6, 0x8F, 0xB8, 0xE6);
            return new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));
        }
    }
}
