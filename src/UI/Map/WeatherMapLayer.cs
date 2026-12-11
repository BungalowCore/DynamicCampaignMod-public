using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.WeatherPanel;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Color = Noesis.Color;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;
using MapPolygon = MapControl.MapPolygon;
using Path = Noesis.Path;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework C2) The weather overlay on the campaign
    // map, shown while the weather panel is open (WeatherViewModel holds the choices). Weather is seen everywhere, never under the fog of war
    // (satellites, forecasts), so the layer sits above the fog and under the bases and units (inserted before the campaign map's
    // own layer, attached right after the fog). Its parts, bottom to top:
    // - the main colour layer: one texture over the theatre, draped on the globe after the fog as FogLayer's (GlobeDrape.Weather), 0.25
    //   degrees a pixel, bilinear between the model's 0.5-degree grid (WeatherModel.Grid), the sea state off land, the effect zones hatched in it;
    // - lines (BakedLine, pooled): the zones' edges, the isobars every 4 hPa with their labels and the highs and lows, the selected storm's
    //   cone (MapPolygon), its past track solid and its forecast dashed (in Storm tracking every storm's, faintly);
    // - marks (MapPanel): the rain and fog symbols (a coarse lattice zoomed out, a fine one zoomed in, only those in view), the storms'
    //   meteorological symbols with their names (whatever the layer; a click picks the storm, as its card), the forecast points' labels;
    // - wind particles (WindStreaks, thousands of single streaks drifting with the grid's wind at a speed on screen by the
    //   wind's, one Unity mesh a frame drawn into a fading render texture shown as one Image);
    // - the hover plate (above the units: its own panel at the end of the map's elements).
    // A moment's work (grid, image, isobars, zones, symbols: WeatherFrame.Build, 60-95 ms) is done off the main thread (the model is thread-
    // safe; the frame is read-only once built) whenever the moment shown (the game's hour, or the timeline's forecast), the layer or the zones
    // switch change, at most every BuildSeconds (every ClockSeconds when only the game's hour moved on: a fast clock); the main thread only
    // uploads the image (into the same texture, the last image's buffer drawn into again) and places the pooled elements. The timeline
    // never moves the units: only the weather shown changes.
    // ((Globe map, package 4) On the globe: the colour image draped on the sphere after the fog (GlobeDrape.Weather, straight
    // pixels); the marks, storms, highs and lows as they are (they follow the projection), the isobars' numbers with their lines; the
    // symbols' view box globe-safe across the date line (ViewBox); the readout and the forecast labels by the Try forms (nothing off the
    // disc); the wind by WindStreaks' exact orthographic view. The lines themselves (Line, the pooled BakedLines, the storm cone) are package
    // 3's: the game's line renderer draws them (GlobeLines' "weather" group).)
    internal sealed class WeatherMapLayer
    {
        private const double StepDeg = 0.5, CellDeg = 0.25, BuildSeconds = 0.2, ClockSeconds = 1.0;

        private readonly CampaignSim _sim;
        private readonly WeatherViewModel _vm;
        private GeoBounds _bounds;
        private int _width, _height;

        private Grid _root;
        private MapPanel _marks, _storms, _hoverPanel;
        private Canvas _lines;
        private UnityEngine.Texture2D _texture;
        private Border _hover;
        private TextBlock _hoverHead, _hoverBody;
        private readonly WindStreaks _wind = new WindStreaks();
        private CampaignView _view;
        private MouseEventHandler _onMove;

        private System.Threading.Tasks.Task<WeatherFrame> _building;
        private WeatherFrame _frame;
        // The timeline's offset the frame shown (and the one being built) is for.
        private int _frameOffset, _buildingOffset;
        private bool[] _water;
        private float _lastBuild = -1000;
        private bool _dirty = true;
        private WeatherFrame _symbolsFrame;
        private bool _symbolsCoarse, _symbolsOff;

        public WeatherMapLayer(CampaignSim sim, WeatherViewModel vm)
        {
            _sim = sim;
            _vm = vm;
            _vm.Changed += () => _dirty = true;
        }

        // Shown while the weather panel is open (CampaignUI.Tick); hidden, nothing is built or drawn.
        public bool Shown { get; set; }

        // ((Rework N1) Where the cursor's readout is, so the sea lanes' tooltip goes beside it, not over it, LaneLayer: shown, flipped to
        // the cursor's left and above it, and its height.)
        public (bool Shown, bool Left, bool Up, double Height) Readout =>
            Shown && _hover != null && _hover.Visibility == Visibility.Visible
                ? (true, _hover.HorizontalAlignment == HorizontalAlignment.Right, _hover.VerticalAlignment == VerticalAlignment.Bottom, _hover.ActualHeight)
                : (false, false, false, 0);

        public MapBase Map => _marks?.ParentMap;

        public void Attach()
        {
            _bounds = _sim.State.Definition.bounds;
            (_width, _height) = WeatherFrame.SizeOf(_bounds, CellDeg);
            _texture = new UnityEngine.Texture2D(_width, _height, UnityEngine.TextureFormat.RGBA32, false)
            {
                filterMode = UnityEngine.FilterMode.Bilinear, wrapMode = UnityEngine.TextureWrapMode.Clamp,
            };
            _lines = new Canvas { IsHitTestVisible = false };
            _marks = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            // (The storms' symbols take a click: their panel is hit-testable, its empty space not.)
            _storms = MapBinding.Bind(new MapPanel());
            _root = new Grid { Visibility = Visibility.Collapsed };
            // (The particles under the labels and symbols, not over them.)
            _root.Children.Add(_lines);
            _root.Children.Add(_wind.Image);
            _root.Children.Add(_marks);
            _root.Children.Add(_storms);
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            // Under the units: before the campaign map's own layer (the fog, attached before, went in at the front: this is above it).
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) : 0;
            map.ForegroundElements.Insert(Math.Max(0, index), _root);

            _hoverHead = new TextBlock { FontSize = 12, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE8)) };
            _hoverBody = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(255, 0xC8, 0xCE, 0xD4)) };
            var stack = new StackPanel();
            stack.Children.Add(_hoverHead);
            stack.Children.Add(_hoverBody);
            _hover = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(225, 0x10, 0x14, 0x18)), BorderBrush = new SolidColorBrush(Color.FromArgb(255, 0x50, 0x58, 0x60)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(2), Padding = new Thickness(7, 4, 7, 5), Child = stack,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(18, 16, 0, 0),
                IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            };
            _hoverPanel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _hoverPanel.Children.Add(_hover);
            map.ForegroundElements.Add(_hoverPanel);

            _view = CampaignView.Instance;
            _onMove = (sender, args) => Hover(args);
            _view.PreviewMouseMove += _onMove;
            _dirty = true;
        }

        public void Detach()
        {
            if (_view != null && _onMove != null)
                _view.PreviewMouseMove -= _onMove;
            _view = null;
            // (The map's elements taken off in a try: the textures are let go whatever happens there.)
            try
            {
                if (Singleton<CampaignViewModel>.InstanceExists())
                {
                    MapViewModel map = Singleton<CampaignViewModel>.Instance.Map?.Map;
                    if (_root != null)
                        map?.ForegroundElements.Remove(_root);
                    if (_hoverPanel != null)
                        map?.ForegroundElements.Remove(_hoverPanel);
                }
            }
            finally
            {
                try
                {
                    _root?.Children.Remove(_wind.Image);
                }
                finally
                {
                    _wind.Dispose();
                    // ((Globe map, package 4) The globe's drape lets go of the texture before it is destroyed, as the fog's.)
                    GlobeDrape.Weather(null, false, 0, 0, 0, 0);
                    _draped = false;
                    if (_texture != null)
                        UnityEngine.Object.Destroy(_texture);
                    _texture = null;
                }
            }
            _root = null;
            _hoverPanel = null;
            _frame = null;
            _building = null;
            foreach (IPool pool in new IPool[] { _polylines, _labels, _symbols, _stormMarks, _dots })
                pool?.Clear();
            _polylines = null;
            _dots = null;
            _labels = _stormMarks = null;
            _symbols = null;
            _cone = null;
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // Each frame (CampaignUI.Frame).

        public void Frame()
        {
            if (_root == null)
                return;
            // ((0.25.1 TEST 3) Hidden too by the test menu's "Perf test: hide the weather" (MapPerf).)
            bool shown = Shown && !MapPerf.HideWeather;
            Visibility visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (_root.Visibility != visibility)
            {
                _root.Visibility = visibility;
                // ((Globe map, package 3) Its lines are the game's (GlobeLines' "weather" group): shown and hidden with the layer.)
                GlobeLines.Restyle(GlobeLines.Weather);
                // ((Globe map, package 5) The storm cone is one of the game's Noesis shapes, polled by its line camera with no
                // event: a still globe drawn again at once, so the cone goes with the panel while paused (not on the weather group's wake).)
                GlobeIdle.Wake(GlobeIdle.Paths);
            }
            // ((Globe map, package 4) The colour image is draped on the sphere (GlobeDrape, after the fog); the drape is told only
            // when that changes.)
            if (!shown)
            {
                Drape(false);
                _hover.Visibility = Visibility.Collapsed;
                _wind.Hide();
                return;
            }
            float dt = Math.Min(0.1f, UnityEngine.Time.unscaledDeltaTime);
            _vm.Advance(dt);
            TakeBuilt();
            StartBuild();
            Drape(GlobeDrape.WeatherDraped && _frame != null);
            if (_frame == null)
                return;
            MapBase map = Map;
            if (map == null)
                return;
            // (What it costs the main thread, in the log: the first redraws, and the per-frame work averaged over its first 600 frames.)
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            if (_dirty)
            {
                _dirty = false;
                _symbolsFrame = null;
                _labelsZoom = float.NaN;
                Redraw(map);
                if (_redrawsLogged++ < 5)
                    Plugin.Log.LogInfo($"Weather overlay redrawn in {Ms(start):0.0} ms ({_frame.Isobars.Count} isobars of {_frame.Isobars.Sum(i => i.Points.Count)} points"
                                       + $" drawn {(_vm.ShowIsobars ? "yes" : "no")}, {_frame.Storms.Count} storms; frame built in {_frame.BuildMs:0} ms off the main thread).");
                start = System.Diagnostics.Stopwatch.GetTimestamp();
            }
            Symbols(map);
            ForecastLabels(map);
            Particles(map, dt);
            RefreshHover(map);
            if (_costFrames < 600)
            {
                _costMs += Ms(start);
                if (++_costFrames == 600)
                    Plugin.Log.LogInfo($"Weather overlay: {_costMs / 600:0.00} ms a frame on the main thread on average (wind streaks {_wind.Count}, symbols, follow).");
            }
        }

        private int _redrawsLogged, _costFrames;
        private double _costMs;

        // ((Globe map, package 4) Whether the texture is handed to the globe's drape now; the drape called only on a change (the
        // panel opened or closed: a new frame's upload goes into the same texture, which the drape keeps drawing).
        private bool _draped, _globeLogged;

        // ((Package 4) No image built or uploaded with its drape switched off: nothing would show it.)
        private static bool NoImage => !GlobeDrape.WeatherDraped;

        private void Drape(bool on)
        {
            if (on == _draped)
                return;
            _draped = on;
            GlobeDrape.Weather(on ? _texture : null, on, _bounds.latMin, _bounds.latMin + _height * CellDeg, _bounds.lonMin, _bounds.lonMin + _width * CellDeg);
            if (on && !_globeLogged)
            {
                _globeLogged = true;
                Plugin.Log.LogInfo($"Weather on the globe: image draped (pixels straight), marks on the globe, lines by the game's renderer, "
                                   + $"wind {(WindStreaks.OrthoOnGlobe ? "ORTHO" : "hidden")}.");
            }
        }

        private static double Ms(long since) => (System.Diagnostics.Stopwatch.GetTimestamp() - since) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        private (DateTime Utc, WeatherLayer Layer, bool Zones) KeyNow => (_vm.ShownUtc, _vm.Layer, _vm.ShowZones);

        private void StartBuild()
        {
            if (_building != null || UnityEngine.Time.realtimeSinceStartup - _lastBuild < BuildSeconds)
                return;
            var key = KeyNow;
            if (_frame != null && _frame.Utc == key.Utc && _frame.Layer == key.Layer && _frame.Zones == key.Zones && _frame.NoImage == NoImage)
                return;
            // (Only the game's hour moved on, the player's choices the same: at most every ClockSeconds, so a fast clock (a game hour a
            // second and more) doesn't keep the threads and the collector busy; a choice or the timeline answers within BuildSeconds.)
            bool clockOnly = _frame != null && _frame.Layer == key.Layer && _frame.Zones == key.Zones && _frameOffset == _vm.Timeline.OffsetHours
                             && _frame.NoImage == NoImage;
            if (clockOnly && UnityEngine.Time.realtimeSinceStartup - _lastBuild < ClockSeconds)
                return;
            _lastBuild = UnityEngine.Time.realtimeSinceStartup;
            _buildingOffset = _vm.Timeline.OffsetHours;
            var request = new WeatherFrame.Request
            {
                Model = _vm.Model, Area = _bounds, StepDeg = StepDeg, CellDeg = CellDeg, Utc = key.Utc, Layer = key.Layer, Zones = key.Zones,
                Water = _water, Width = _width, Height = _height, Pixels = _frame?.Pixels,
                NoImage = NoImage,
            };
            Core.Geo.NavGrid nav = _sim.Nav;
            GeoBounds bounds = _bounds;
            if (_water == null)
                Plugin.Log.LogInfo($"Weather overlay: {_width} x {_height} image at {CellDeg} degrees, grid every {StepDeg} degrees, built off the main thread.");
            // (The water mask once, on the first build's thread: the terrain is only read. Kept from the request when it is done.)
            _request = request;
            _building = System.Threading.Tasks.Task.Run(() =>
            {
                if (request.Water == null)
                    request.Water = WeatherFrame.WaterOf(bounds, CellDeg, nav.IsWater);
                return WeatherFrame.Build(request);
            });
        }

        private WeatherFrame.Request _request;
        private int _logged, _failures;

        private void TakeBuilt()
        {
            if (_building == null || !_building.IsCompleted)
                return;
            System.Threading.Tasks.Task<WeatherFrame> done = _building;
            _building = null;
            if (done.IsFaulted || done.IsCanceled)
            {
                if (_failures++ < 3)
                    Plugin.Log.LogError($"Weather overlay: a frame failed: {done.Exception?.GetBaseException()}");
                return;
            }
            WeatherFrame frame = done.Result;
            _water = _water ?? _request?.Water;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (!frame.NoImage && frame.Pixels != null)
            {
                _texture.LoadRawTextureData(frame.Pixels);
                _texture.Apply(false);
                // ((Merge of package 5, its point P5-9) Only the texture changed (the drape keeps it, nothing re-recorded): a still globe
                // rendered again (GlobeIdle), so a new weather picture while paused is not up to a quarter second late.)
                GlobeIdle.Wake(GlobeIdle.Drape);
            }
            _frame = frame;
            _frameOffset = _buildingOffset;
            _dirty = true;
            if (_logged++ < 3)
                Plugin.Log.LogInfo($"Weather overlay frame {frame.Utc:yyyy-MM-dd HH}Z {frame.Layer}: built in {frame.BuildMs:0} ms off the main thread (grid {frame.GridMs:0}, image {frame.ImageMs:0}, lines {frame.LinesMs:0}); uploaded in {clock.Elapsed.TotalMilliseconds:0.0} ms.");
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // The lines and marks of a frame (or after a choice changed).

        private interface IPool
        {
            void Clear();
        }

        // Elements made once and kept: each redraw takes them in turn (Next) and hides those left over (Finish).
        private sealed class Pool<T> : IPool where T : FrameworkElement
        {
            private readonly Func<T> _make;
            private readonly Func<Panel> _parent;
            private readonly List<T> _items = new List<T>();
            private int _used;

            public Pool(Func<Panel> parent, Func<T> make)
            {
                _parent = parent;
                _make = make;
            }

            public T Next()
            {
                if (_used == _items.Count)
                {
                    T made = _make();
                    _items.Add(made);
                    _parent().Children.Add(made);
                }
                T item = _items[_used++];
                item.Visibility = Visibility.Visible;
                return item;
            }

            public void Finish()
            {
                for (int i = _used; i < _items.Count; i++)
                    _items[i].Visibility = Visibility.Collapsed;
                _used = 0;
            }

            public void Clear()
            {
                _items.Clear();
                _used = 0;
            }
        }

        private Pool<BakedLine> _polylines;
        private Pool<Border> _dots;
        private Pool<Border> _labels, _stormMarks;
        private Pool<Path> _symbols;
        private MapPolygon _cone;

        private void Pools(MapBase map)
        {
            if (_polylines != null)
                return;
            _polylines = new Pool<BakedLine>(() => _lines, () =>
            {
                // ((Globe map, package 3) On the globe the game's own line (GlobeLines' "weather" group): a casing on the group's byte, a line one over.)
                var line = MapBinding.Bind(new BakedLine { IsHitTestVisible = false, GlobeGroup = GlobeLines.Weather, GlobeLayerOffset = 1 });
                line.ParentMap = map;
                return line;
            });
            // (A dot on a track: a round plate the same size at every zoom, dark-edged.)
            _dots = new Pool<Border>(() => _marks, () => new Border
            {
                IsHitTestVisible = false, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1),
                BorderBrush = Brush(Color.FromArgb(200, 0x10, 0x14, 0x18)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            _labels = new Pool<Border>(() => _marks, Plate);
            _stormMarks = new Pool<Border>(() => _storms, () =>
            {
                var border = new Border { Background = Brush(Color.FromArgb(0, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
                border.MouseLeftButtonDown += (sender, args) =>
                {
                    if ((sender as Border)?.Tag is string id && _vm.HasCard(id))
                    {
                        _vm.SelectStorm(id);
                        args.Handled = true;
                    }
                };
                return border;
            });
            _symbols = new Pool<Path>(() => _marks, () => new Path
            {
                Width = 14, Height = 14, Stretch = Stretch.None, IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
        }

        // A dark plate with one or two lines (the isobars' labels, H and L, the forecast points, the storms' names).
        private static Border Plate()
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { FontSize = 11 });
            stack.Children.Add(new TextBlock { FontSize = 10, Visibility = Visibility.Collapsed });
            return new Border
            {
                Child = stack, CornerRadius = new CornerRadius(2), Padding = new Thickness(4, 0, 4, 1), IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
        }

        private static readonly Dictionary<uint, SolidColorBrush> BrushCache = new Dictionary<uint, SolidColorBrush>();

        private static SolidColorBrush Brush(Color c)
        {
            uint key = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            if (!BrushCache.TryGetValue(key, out SolidColorBrush brush))
                BrushCache[key] = brush = new SolidColorBrush(c);
            return brush;
        }

        private static Color Rgb(Rgba c, byte alpha = 255) => Color.FromArgb(alpha, c.R, c.G, c.B);

        private static readonly Color PlateColour = Color.FromArgb(190, 0x10, 0x14, 0x18), Casing = Color.FromArgb(150, 0x08, 0x0C, 0x12);

        private Border Label(GeoPoint at, string big, string small, Color colour, float size, bool plate, Thickness margin = default,
            VerticalAlignment vertical = VerticalAlignment.Center, FontWeight? weight = null, HorizontalAlignment horizontal = HorizontalAlignment.Center)
        {
            Border label = _labels.Next();
            label.Background = plate ? Brush(PlateColour) : null;
            label.Margin = margin;
            label.VerticalAlignment = vertical;
            label.HorizontalAlignment = horizontal;
            var stack = (StackPanel)label.Child;
            var first = (TextBlock)stack.Children[0];
            var second = (TextBlock)stack.Children[1];
            first.Text = big;
            first.FontSize = size;
            first.FontWeight = weight ?? FontWeight.SemiBold;
            first.Foreground = Brush(colour);
            first.HorizontalAlignment = HorizontalAlignment.Center;
            second.Visibility = small != null ? Visibility.Visible : Visibility.Collapsed;
            if (small != null)
            {
                second.Text = small;
                second.Foreground = Brush(colour);
                second.HorizontalAlignment = HorizontalAlignment.Center;
            }
            MapPanel.SetLocation(label, GameGeo.Location(at));
            return label;
        }

        // A line through points (theatre longitudes, continuous): given from its first point on, so it never jumps a turn at the date line
        // (GameGeo.PositionAlong; MapPath shifts a line by its first point's offset alone). (A coloured line alone
        // vanished in the wind layer's own colours) With `cased`, a dark line 2.5 px wider under it first.
        private void Line(IReadOnlyList<GeoPoint> points, Color colour, float thickness, string dashes = null, bool cased = false)
        {
            if (points.Count < 2)
                return;
            List<GeoPosition> along = Along(points);
            if (cased)
            {
                BakedLine under = _polylines.Next();
                under.GlobeLayerOffset = 0;
                under.Stroke = Brush(Casing);
                under.StrokeThickness = thickness + 2.5f;
                under.StrokeDashArray = null;
                under.Locations = along;
            }
            BakedLine line = _polylines.Next();
            line.GlobeLayerOffset = 1;
            line.Stroke = Brush(colour);
            line.StrokeThickness = thickness;
            line.StrokeDashArray = dashes;
            line.Locations = along;
        }

        private static List<GeoPosition> Along(IReadOnlyList<GeoPoint> points)
        {
            double lon0 = GeoPoint.Lon180(points[0].Lon), shift = lon0 - points[0].Lon;
            var list = new List<GeoPosition>(points.Count);
            foreach (GeoPoint p in points)
                list.Add(GameGeo.Unwrapped(p.Lat, p.Lon + shift));
            return list;
        }

        // A dot on a track (`size` px across).
        private void Dot(GeoPoint at, Color colour, float size)
        {
            Border dot = _dots.Next();
            dot.Background = Brush(colour);
            dot.Width = dot.Height = size;
            dot.CornerRadius = new CornerRadius(size / 2);
            MapPanel.SetLocation(dot, GameGeo.Location(at));
        }

        // The point a share of a line's length along it (isobar labels spaced by length: a simplified line's points are not).
        private static GeoPoint PointAlong(IReadOnlyList<GeoPoint> points, double share)
        {
            double goal = Contours.LengthDeg(points) * share, sum = 0;
            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].Lon - points[i - 1].Lon, dy = points[i].Lat - points[i - 1].Lat, leg = Math.Sqrt(dx * dx + dy * dy);
                if (sum + leg >= goal && leg > 0)
                {
                    double t = (goal - sum) / leg;
                    return new GeoPoint(points[i - 1].Lat + dy * t, points[i - 1].Lon + dx * t);
                }
                sum += leg;
            }
            return points[points.Count - 1];
        }

        private static readonly Color IsobarColour = Color.FromArgb(150, 255, 255, 255), IsobarText = Color.FromArgb(235, 0xE8, 0xEC, 0xF0);
        private static readonly Color High = Color.FromArgb(255, 0x6C, 0xA8, 0xFF), Low = Color.FromArgb(255, 0xFF, 0x64, 0x58);

        private void Redraw(MapBase map)
        {
            Pools(map);
            WeatherFrame f = _frame;
            // The zones' edges, cased dark: fog, patrol craft in port (round the whole of sea state 7+), then decks closed last, on top.
            if (_vm.ShowZones)
            {
                foreach (List<GeoPoint> edge in f.FogEdges)
                    Line(edge, Rgb(WeatherZones.FogColour, 220), 1.4f, "3 2", true);
                foreach (List<GeoPoint> edge in f.PatrolEdges)
                    Line(edge, Rgb(WeatherZones.PatrolColour, 240), 1.6f, null, true);
                foreach (List<GeoPoint> edge in f.DecksEdges)
                    Line(edge, Rgb(WeatherZones.DecksColour, 255), 2f, null, true);
            }
            // The isobars, labelled along the longer ones (by length: 8 degrees and more, two labels from 40); the highs and lows on a
            // plate (none on a tracked storm: WeatherFrame drops them).
            if (_vm.ShowIsobars)
            {
                foreach (WeatherFrame.Isobar isobar in f.Isobars)
                {
                    bool major = isobar.Hpa % 20 == 0;
                    Line(isobar.Points, major ? Color.FromArgb(190, 255, 255, 255) : IsobarColour, major ? 1.5f : 1f);
                    double length = Contours.LengthDeg(isobar.Points);
                    // ((Globe map, package 4) The numbers follow their lines: shown only when GlobeLines draws (ByGame), never a
                    // number with no line under it. The highs' and lows' plates and the storms show either way.)
                    if (length < 8 || !GlobeLines.ByGame)
                        continue;
                    foreach (double at in length >= 40 ? new[] { 0.25, 0.75 } : new[] { 0.5 })
                        Label(PointAlong(isobar.Points, at), $"{isobar.Hpa:0}", null, IsobarText, 10, true);
                }
                foreach (var (point, high, hpa) in f.Centres)
                    Label(point, high ? "H" : "L", $"{hpa:0}", high ? High : Low, 18, true, weight: FontWeight.Bold);
            }
            _forecastLabels.Clear();
            StormTracks();
            _polylines.Finish();
            _dots.Finish();
            _labels.Finish();
            Storms();
        }

        // The selected storm's track from now's report (past solid with a dot every 12 h, the forecast dashed through +24/+48/+72 h, each
        // forecast point labelled with its time, wind and category, the cone round it); in Storm tracking, every other storm's track and
        // forecast faintly, unlabelled.
        private readonly List<(Border Label, GeoPoint Point)> _forecastLabels = new List<(Border, GeoPoint)>();

        private void StormTracks()
        {
            IReadOnlyList<StormReport> reports = _vm.Model.Storms(_vm.NowHour);
            bool all = _vm.Layer == WeatherLayer.Storms;
            StormReport selected = reports.FirstOrDefault(r => r.Id == _vm.SelectedStorm);
            foreach (StormReport r in reports)
            {
                bool chosen = ReferenceEquals(r, selected);
                if (!chosen && !all)
                    continue;
                Rgba colour = StormCard.ColourOf(r.Now.WindKn, r.Kind == StormKind.Tropical);
                Color line = chosen ? Color.FromArgb(240, 0xF4, 0xF4, 0xF4) : Rgb(colour, 170);
                var past = r.Past.Select(p => p.Point).Concat(new[] { r.Now.Point }).ToList();
                Line(past, line, chosen ? 2.2f : 1.2f, null, chosen);
                var ahead = new[] { r.Now.Point }.Concat(r.Forecast.Select(p => p.Point)).ToList();
                Line(ahead, line, chosen ? 2.2f : 1.2f, "4 3", chosen);
                if (!chosen)
                    continue;
                for (int i = 0; i < r.Past.Count; i += 2)
                    Dot(r.Past[i].Point, Color.FromArgb(220, 0xF4, 0xF4, 0xF4), 6);
                foreach (StormPoint p in r.Forecast)
                {
                    Rgba c = StormCard.ColourOf(p.WindKn, r.Kind == StormKind.Tropical && !p.Category.StartsWith("Post"));
                    Dot(p.Point, Rgb(c), 10);
                    Border label = Label(p.Point, StormCard.PointLabel(p, r.Now.Utc), null, Color.FromArgb(255, 0xF0, 0xF0, 0xF0), 11, true, new Thickness(0, 0, 0, 10),
                        VerticalAlignment.Bottom);
                    _forecastLabels.Add((label, p.Point));
                }
                // (Right of the storm's symbol, clear of its name plate below it.)
                Label(r.Now.Point, $"Now · {r.Now.WindKn:0} kn {StormCard.BadgeOf(r.Now.Category)} · {r.Now.PressureHpa:0} hPa", null, Color.FromArgb(255, 0xF0, 0xA0, 0x30), 11, true,
                    new Thickness(20, 0, 0, 0), VerticalAlignment.Center, horizontal: HorizontalAlignment.Left);
            }
            // The cone (one, the selected storm's).
            if (_cone == null)
            {
                _cone = MapBinding.Bind(new MapPolygon { IsHitTestVisible = false, StrokeThickness = 1 });
                _cone.ParentMap = Map;
                _lines.Children.Insert(0, _cone);
            }
            if (selected != null && selected.Forecast.Count > 0)
            {
                Rgba colour = StormCard.ColourOf(selected.Now.WindKn, selected.Kind == StormKind.Tropical);
                _cone.Fill = Brush(Rgb(colour, 45));
                _cone.Stroke = Brush(Rgb(colour, 170));
                // ((Globe map, package 3) A new array, not a List: the game copies and projects a List again every frame (MapPath.MutatesInPlace).)
                _cone.Locations = Along(StormCard.ConeOf(selected)).ToArray();
                _cone.Visibility = Visibility.Visible;
            }
            else
            {
                _cone.Visibility = Visibility.Collapsed;
            }
            // ((Merge of package 5) The cone is one of the game's Noesis shapes, which its line camera only polls (no event, GlobeIdle's P5-3):
            // a still globe rendered again so a new cone, or one gone, shows at once while paused. Once a redraw, never per frame.)
            GlobeIdle.Wake(GlobeIdle.Paths);
        }

        // The forecast points' labels that would overlap on screen at this zoom: a later one hidden under an earlier
        // one (both are at their point, above it). Looked at again when the zoom changes.
        private float _labelsZoom = float.NaN;

        private void ForecastLabels(MapBase map)
        {
            if (_forecastLabels.Count < 2 || map.ZoomLevel == _labelsZoom)
                return;
            _labelsZoom = map.ZoomLevel;
            var shown = new List<(double X, double Y, double Half)>();
            foreach (var (label, point) in _forecastLabels)
            {
                // ((Globe map, package 4) The far side's point is no clash: LocationToView would mirror it onto the near side.)
                if (!map.TryLocationToView(GameGeo.Position(point), out Point at))
                {
                    label.Visibility = Visibility.Visible;
                    continue;
                }
                string text = ((TextBlock)((StackPanel)label.Child).Children[0]).Text ?? "";
                double half = text.Length * 3.3 + 6;
                bool clash = shown.Any(s => Math.Abs(s.X - at.X) < s.Half + half && Math.Abs(s.Y - at.Y) < 18);
                label.Visibility = clash ? Visibility.Collapsed : Visibility.Visible;
                if (!clash)
                    shown.Add((at.X, at.Y, half));
            }
        }

        // The storms where they are at the moment shown, whatever the layer: the meteorological symbol (a tropical cyclone's two arms, filled
        // at typhoon strength, mirrored south of the equator; a gale low's L), coloured by strength and cased dark, its name below; a click
        // picks it, as its card (only a storm with a card: one forming after now, seen on a forecast moment, has no track yet).
        private static Geometry _north, _south;

        private void Storms()
        {
            _north = _north ?? Geometry.Parse("M 12,7 C 17,4.5 21,6.5 22.5,11 M 12,17 C 7,19.5 3,17.5 1.5,13");
            _south = _south ?? Geometry.Parse("M 12,7 C 7,4.5 3,6.5 1.5,11 M 12,17 C 17,19.5 21,17.5 22.5,13");
            foreach (StormReport r in _frame.Storms)
            {
                bool tropical = r.Kind == StormKind.Tropical;
                bool chosen = r.Id == _vm.SelectedStorm;
                bool carded = _vm.HasCard(r.Id);
                Rgba colour = StormCard.ColourOf(r.Now.WindKn, tropical);
                Border mark = _stormMarks.Next();
                mark.Tag = carded ? r.Id : null;
                mark.ToolTip = carded
                    ? $"{r.Now.Label}: {r.Now.WindKn:0} kn, {r.Now.PressureHpa:0} hPa ({r.Now.Category}). Click for its track and forecast."
                    : $"{r.Now.Label}: {r.Now.WindKn:0} kn, {r.Now.PressureHpa:0} hPa ({r.Now.Category}). Forecast: it forms after now; its track shows once it has formed.";
                var stack = mark.Child as StackPanel;
                if (stack == null)
                {
                    stack = new StackPanel();
                    // (The arms a stroke over a dark casing, the eye its own circle: a fill on the arms' open figures would fill their curves.)
                    var made = new Grid { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Center };
                    made.Children.Add(new Path { Width = 24, Height = 24, Stretch = Stretch.None, Stroke = Brush(Casing), StrokeThickness = 5 });
                    made.Children.Add(new Ellipse { Width = 13, Height = 13, Stroke = Brush(Casing), StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    made.Children.Add(new Path { Width = 24, Height = 24, Stretch = Stretch.None });
                    made.Children.Add(new Ellipse { Width = 10, Height = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                    stack.Children.Add(made);
                    // (A gale low's L on a dark round plate, readable over any colour.)
                    stack.Children.Add(new Border
                    {
                        Background = Brush(Color.FromArgb(150, 0x08, 0x0C, 0x12)), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0, 5, 0),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Child = new TextBlock { FontSize = 20, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, Text = "L" },
                    });
                    stack.Children.Add(new Border
                    {
                        Background = Brush(PlateColour), CornerRadius = new CornerRadius(2), Padding = new Thickness(4, 0, 4, 1), Margin = new Thickness(0, 1, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Center, Child = new TextBlock { FontSize = 11, FontWeight = FontWeight.SemiBold },
                    });
                    mark.Child = stack;
                }
                var cyclone = (Grid)stack.Children[0];
                var casing = (Path)cyclone.Children[0];
                var arms = (Path)cyclone.Children[2];
                var eye = (Ellipse)cyclone.Children[3];
                var letterPlate = (Border)stack.Children[1];
                var letter = (TextBlock)letterPlate.Child;
                var name = (TextBlock)((Border)stack.Children[2]).Child;
                cyclone.Visibility = tropical ? Visibility.Visible : Visibility.Collapsed;
                letterPlate.Visibility = tropical ? Visibility.Collapsed : Visibility.Visible;
                if (tropical)
                {
                    casing.Data = arms.Data = r.Now.Point.Lat < 0 ? _south : _north;
                    arms.Stroke = eye.Stroke = Brush(Rgb(colour));
                    arms.StrokeThickness = eye.StrokeThickness = chosen ? 3f : 2.4f;
                    eye.Fill = r.Now.WindKn >= WeatherModel.TyphoonKn ? Brush(Rgb(colour)) : null;
                }
                else
                {
                    letter.Foreground = Brush(Rgb(colour));
                }
                // ("Typhoon Kit · 95 kn", "Gale 984 hPa · 45 kn"; one forming after now said to be a forecast.)
                name.Text = carded ? $"{r.Now.Label} · {r.Now.WindKn:0} kn" : $"{r.Now.Label} · {r.Now.WindKn:0} kn (forecast)";
                name.Foreground = Brush(chosen ? Color.FromArgb(255, 0xF0, 0xA0, 0x30) : Color.FromArgb(255, 0xF0, 0xF0, 0xF0));
                // (Its top above the point by half the symbol, so the symbol is centred on the storm and the name hangs below it.)
                mark.Margin = new Thickness(0, tropical ? -12 : -14, 0, 0);
                MapPanel.SetLocation(mark, GameGeo.Location(r.Now.Point));
            }
            _stormMarks.Finish();
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // The rain and fog symbols: those in view (and a margin), the coarse lattice when zoomed out. Placed again when the view moves
        // past its margin or the zoom crosses the lattice's threshold.

        private static readonly Dictionary<WeatherSymbol, Geometry> SymbolShapes = new Dictionary<WeatherSymbol, Geometry>();

        private static Geometry ShapeOf(WeatherSymbol symbol)
        {
            if (SymbolShapes.TryGetValue(symbol, out Geometry shape))
                return shape;
            string data = symbol switch
            {
                WeatherSymbol.Rain => "M 2.5,9 A 1.6,1.6 0 1 0 5.7,9 A 1.6,1.6 0 1 0 2.5,9 Z M 8.3,9 A 1.6,1.6 0 1 0 11.5,9 A 1.6,1.6 0 1 0 8.3,9 Z M 5.4,4 A 1.6,1.6 0 1 0 8.6,4 A 1.6,1.6 0 1 0 5.4,4 Z",
                WeatherSymbol.HeavyRain => "M 1.5,10 A 1.7,1.7 0 1 0 4.9,10 A 1.7,1.7 0 1 0 1.5,10 Z M 9.1,10 A 1.7,1.7 0 1 0 12.5,10 A 1.7,1.7 0 1 0 9.1,10 Z M 5.3,3.5 A 1.7,1.7 0 1 0 8.7,3.5 A 1.7,1.7 0 1 0 5.3,3.5 Z M 5.3,10 A 1.7,1.7 0 1 0 8.7,10 A 1.7,1.7 0 1 0 5.3,10 Z",
                WeatherSymbol.Thunder => "M 8,0 L 2.5,8 L 6.5,8 L 4.5,14 L 11.5,5 L 7.5,5 L 9.5,0 Z",
                WeatherSymbol.Snow => "M 7,1 L 7,13 M 1.8,4 L 12.2,10 M 1.8,10 L 12.2,4",
                _ => "M 1,4 L 13,4 M 1,7 L 13,7 M 1,10 L 13,10",
            };
            return SymbolShapes[symbol] = Geometry.Parse(data);
        }

        private static readonly Color RainColour = Color.FromArgb(255, 0x8C, 0xC0, 0xFF), HeavyColour = Color.FromArgb(255, 0x5A, 0x84, 0xFF),
            ThunderColour = Color.FromArgb(255, 0xFF, 0xD8, 0x4A), SnowColour = Color.FromArgb(255, 0xF4, 0xF8, 0xFF), FogSymbolColour = Color.FromArgb(255, 0xE4, 0xE8, 0xEE);

        private (double South, double West, double North, double East) _symbolsBox;

        private void Symbols(MapBase map)
        {
            if (!_vm.ShowSymbols)
            {
                if (!_symbolsOff)
                {
                    _symbolsOff = true;
                    _symbolsFrame = null;
                    _symbols?.Finish();
                }
                return;
            }
            var (south, west, north, east) = ViewBox(map);
            bool coarse = east - west > 50;
            bool inside = south >= _symbolsBox.South && north <= _symbolsBox.North && west >= _symbolsBox.West && east <= _symbolsBox.East;
            // (Placed again for another frame, the other lattice, or the view past its margin; nothing allocated to tell.)
            if (!_symbolsOff && ReferenceEquals(_symbolsFrame, _frame) && _symbolsCoarse == coarse && inside)
                return;
            _symbolsOff = false;
            _symbolsFrame = _frame;
            _symbolsCoarse = coarse;
            double mLat = (north - south) * 0.5, mLon = (east - west) * 0.5;
            _symbolsBox = (south - mLat, west - mLon, north + mLat, east + mLon);
            foreach (var (point, symbol, isCoarse) in _frame.Symbols)
            {
                if (coarse && !isCoarse)
                    continue;
                if (point.Lat < _symbolsBox.South || point.Lat > _symbolsBox.North)
                    continue;
                double lon = point.Lon + 360.0 * GeoPoint.TurnNearest(point.Lon, (west + east) / 2);
                if (lon < _symbolsBox.West || lon > _symbolsBox.East)
                    continue;
                Path path = _symbols.Next();
                path.Data = ShapeOf(symbol);
                bool stroked = symbol == WeatherSymbol.Snow || symbol == WeatherSymbol.Fog;
                Color c = symbol switch
                {
                    WeatherSymbol.Rain => RainColour,
                    WeatherSymbol.HeavyRain => HeavyColour,
                    WeatherSymbol.Thunder => ThunderColour,
                    WeatherSymbol.Snow => SnowColour,
                    _ => FogSymbolColour,
                };
                path.Fill = stroked ? null : Brush(c);
                path.Stroke = stroked ? Brush(c) : Brush(Color.FromArgb(160, 0x10, 0x14, 0x18));
                path.StrokeThickness = stroked ? 1.6f : 0.6f;
                MapPanel.SetLocation(path, GameGeo.Location(point));
            }
            _symbols.Finish();
        }

        // The map's view in the theatre's longitudes (continuous, near the view's centre) and latitudes.
        // ((Globe map, package 4) Worked out again only when the view matrix (a zoom) or the
        // projection's centre (a pan) changed, nothing allocated. The game's GetVisibleGeoBounds is not used: across the date line its plain
        // min/max of -180..180 longitudes gives the box inside out, and it allocates. Nine points of the view (corners, edges' middles, centre)
        // through TryViewToGeoPosition: a corner off the disc means the limb is in view (the disc is convex: with all four corners on it, the
        // whole view is), and then the whole theatre (the coarse lattice); else the longitudes taken in the turn nearest the centre's, so a
        // view over 175E..175W is 175..185; wider than 180 degrees (a pole in view), the whole theatre too.
        private double _boxLat = double.NaN, _boxLon;
        private Matrix _boxMatrix;
        private (double South, double West, double North, double East) _box;

        private (double South, double West, double North, double East) ViewBox(MapBase map)
        {
            Matrix m = map.ViewTransform.MapToViewMatrix;
            MapControl.Location centre = map.MapProjection.Center;
            if (m == _boxMatrix && centre.Latitude == _boxLat && centre.Longitude == _boxLon)
                return _box;
            (_boxMatrix, _boxLat, _boxLon) = (m, centre.Latitude, centre.Longitude);
            var whole = (_bounds.latMin, _bounds.lonMin, _bounds.latMax, _bounds.lonMax);
            float w = (float)Math.Max(1, map.RenderSize.Width), h = (float)Math.Max(1, map.RenderSize.Height);
            double middle = _bounds.Continuous(centre.Longitude), south = 90, north = -90, west = double.MaxValue, east = double.MinValue;
            for (int i = 0; i < 9; i++)
            {
                if (!map.TryViewToGeoPosition(new Point(w * (i % 3) / 2, h * (i / 3) / 2), out GeoPosition at))
                    return _box = whole;
                double lon = at._longitude + 360.0 * GeoPoint.TurnNearest(at._longitude, middle);
                (south, north, west, east) = (Math.Min(south, at._latitude), Math.Max(north, at._latitude), Math.Min(west, lon), Math.Max(east, lon));
            }
            return _box = east - west > 180 ? whole : (south, west, north, east);
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // The wind particles: WindStreaks, Windy's way, several thousand single streaks in the view drifting with the hour's
        // wind at a speed on screen by the wind's whatever the zoom, one mesh into a fading render texture.

        private void Particles(MapBase map, float dt)
        {
            // ((Globe map, package 4) Only with WindStreaks.OrthoOnGlobe (the exact orthographic view); off, hidden.)
            if (!_vm.ShowParticles || !WindStreaks.OrthoOnGlobe)
            {
                _wind.Hide();
                return;
            }
            _wind.Frame(map, _frame, _bounds, dt);
        }

        // ---------------------------------------------------------------------------------------------------------------------------
        // The readout under the cursor (anywhere in the theatre, sea or land, the map not covered by a window): the model's
        // sample there at the moment shown, the climate's name.

        private void Hover(MouseEventArgs args)
        {
            try
            {
                MapBase map = Map;
                // ((Globe map, step 1) Not while the overlay is hidden (the test menu's MapPerf.HideWeather), where Frame
                // collapses the readout again each frame: it blinked on every mouse move. ((Globe map, package 5) Nor while a mouse
                // button is held, as the lanes' and the front's: a drag pans the map, no sphere sums on its frames.))
                if (GlobeLines.ButtonHeld(args) || !Shown || MapPerf.HideWeather || map == null || _hover == null || !OverMap(args.Source as DependencyObject, map))
                {
                    _hoverAt = null;
                    if (_hover != null)
                        _hover.Visibility = Visibility.Collapsed;
                    return;
                }
                _hoverAt = args.GetPosition(map);
                ShowHover(map);
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Weather readout: {e.Message}");
            }
        }

        // The cursor's place in the map's view, while it is on the map (null: off it).
        private Point? _hoverAt;
        private float _hoverRefresh;
        private static readonly SolidColorBrush HoverNow = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE8)),
            HoverForecast = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30));

        // Again a few times a second while the cursor rests on the map: the timeline plays, the map pans, the clock
        // runs, and the readout follows (Frame).
        private void RefreshHover(MapBase map)
        {
            if (_hoverAt == null || UnityEngine.Time.realtimeSinceStartup < _hoverRefresh)
                return;
            try
            {
                ShowHover(map);
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Weather readout: {e.Message}");
            }
        }

        private void ShowHover(MapBase map)
        {
            _hoverRefresh = UnityEngine.Time.realtimeSinceStartup + 0.2f;
            Point view = _hoverAt.Value;
            // ((Globe map, package 4) The Try form: off the globe's disc no readout (ViewToLocation gave the weather under its centre).)
            if (!map.TryViewToGeoPosition(view, out GeoPosition at))
            {
                _hover.Visibility = Visibility.Collapsed;
                return;
            }
            var p = new GeoPoint(at._latitude, _bounds.Continuous(at._longitude));
            // (Anywhere in the theatre, land too: over land without the sea state and the effects at sea.)
            if (!_bounds.Contains(p.Lat, p.Lon))
            {
                _hover.Visibility = Visibility.Collapsed;
                return;
            }
            WeatherModel model = _vm.Model;
            DateTime utc = _vm.ShownUtc;
            WeatherSample s = model.At(p, utc);
            IReadOnlyList<string> lines = WeatherReadout.Lines(s, model.ClimateName(p, utc), !_sim.Nav.IsWater(p));
            // (A forecast in the game's orange, as on the panel.)
            bool forecast = !_vm.Timeline.AtNow;
            _hoverHead.Text = forecast ? $"{lines[0]} · FORECAST +{_vm.Timeline.OffsetHours} h" : lines[0];
            _hoverHead.Foreground = forecast ? HoverForecast : HoverNow;
            _hoverBody.Text = string.Join("\n", lines.Skip(1));
            // Right and below the cursor; flipped left (above) near the map's right (bottom) edge so it stays on screen.
            bool left = view.X > map.RenderSize.Width - 330, up = view.Y > map.RenderSize.Height - 170;
            _hover.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            _hover.VerticalAlignment = up ? VerticalAlignment.Bottom : VerticalAlignment.Top;
            _hover.Margin = new Thickness(left ? 0 : 18, up ? 0 : 16, left ? 14 : 0, up ? 12 : 0);
            _hover.Visibility = Visibility.Visible;
            MapPanel.SetLocation(_hover, GameGeo.Location(p));
        }


        private int _hoverFailures;

        // The cursor on the map itself (or something on it), not on a window or a bar over it.
        private static bool OverMap(DependencyObject source, MapBase map)
        {
            for (DependencyObject at = source; at != null; at = VisualTreeHelper.GetParent(at))
            {
                if (ReferenceEquals(at, map))
                    return true;
                if (at is Window)
                    return false;
            }
            return false;
        }
    }
}
