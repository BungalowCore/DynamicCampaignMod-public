using System.Collections.Generic;
using Noesis;
using SeaPower;
using MapBase = MapControl.MapBase;
using IMapElement = MapControl.IMapElement;

namespace DynamicCampaignMod.UI.Map
{
    // ((F16) A line on the campaign map with the game's MapPolyline's properties (Locations, Stroke, StrokeThickness,
    // StrokeDashArray, StrokeDashRoundCaps), placed in our layers' canvases as before.) ((Globe map, package 3: lines on the
    // sphere) It draws nothing itself: it is the forwarder of one line to the game's own line renderer (UI/Map/GlobeLines). A line with a
    // GlobeGroup joins that group; every change below (points, colour, width, dashes, shown or hidden) marks its group dirty, and the group
    // reads the line (its points, look, and whether it and its parents are shown) when the game renders it next. Nothing follows the map's
    // view: a pan costs nothing here.
    // ((Globe map, package 5; the globe is a total conversion, no more old map) The flat map's baking (one
    // geometry per zoom, moved on a pan, clipped and queued) went with the flat map; the name stays, its callers are many.)
    internal sealed class BakedLine : FrameworkElement, IMapElement
    {
        private GeoPosition[] _points;
        private string _dashes;

        public BakedLine()
        {
            IsHitTestVisible = false;
            // ((Globe map, package 3) A line taken off the map leaves its globe group, so a line taken off for good
            // (the datums', the satellites' redrawn) holds no slot of the game's; put back, it joins again.)
            Unloaded += (sender, args) => _group?.Remove(this);
            Loaded += (sender, args) =>
            {
                if (_groupKey != null)
                    (_group = GlobeLines.Group(_groupKey))?.Add(this);
            };
            IsVisibleChanged += (sender, args) => ToGlobe();
        }

        // ((Globe map, package 3: lines on the sphere) The group of the game's line renderer this line goes to (GlobeLines' keys:
        // "rail", "sector", ...; null: none, never drawn); set once, as the line is made.
        public string GlobeGroup
        {
            get => _groupKey;
            set
            {
                if (_groupKey == value)
                    return;
                _group?.Remove(this);
                _groupKey = value;
                (_group = value == null ? null : GlobeLines.Group(value))?.Add(this);
            }
        }

        // Added to the group's layer byte: 0 a casing (under), 1 the ink over it.
        public byte GlobeLayerOffset
        {
            get => _layerOffset;
            set
            {
                if (_layerOffset == value)
                    return;
                _layerOffset = value;
                ToGlobe();
            }
        }

        private string _groupKey;
        private GlobeLineGroup _group;
        private byte _layerOffset;
        private List<GeoPosition> _globePoints;

        // Its points as the game's renderer gets them (GlobeLines.Points: thinned, then every GlobeLines.PointStepDeg along the straight legs
        // between our points, -180..180), made when its group first renders it after a change of its points, then kept.
        internal List<GeoPosition> GlobePoints
        {
            get
            {
                if (_globePoints != null)
                    return _globePoints;
                int n = _points?.Length ?? 0;
                var lat = new double[n];
                var lon = new double[n];
                for (int i = 0; i < n; i++)
                    (lat[i], lon[i]) = (_points[i]._latitude, _points[i]._longitude);
                // ((Package 3, second part) Thinned first (GlobeLines.ThinDeg), then densified.)
                return _globePoints = GlobeLines.Points(lat, lon);
            }
        }

        // Its group to look again at the next frame (the game dedupes a frame's marks); nothing else. Main thread only: the game's dirty list is
        // a plain List (MapStep._dirty), and every caller here is a Noesis setter or event, on the main thread already.
        private void ToGlobe() => _group?.MarkDirty();

        private MapBase _map;

        public MapBase ParentMap
        {
            get => _map;
            set
            {
                if (ReferenceEquals(_map, value))
                    return;
                _map = value;
                ToGlobe();
            }
        }

        public IEnumerable<GeoPosition> Locations
        {
            set
            {
                GeoPosition[] points = value == null ? null : new List<GeoPosition>(value).ToArray();
                // ((The first part) The same points again (the typhoon stretches, the weather's pool, a few times a second): nothing
                // changed, nothing handed over.)
                if (Same(points, _points))
                    return;
                _points = points;
                _globePoints = null;
                ToGlobe();
            }
        }

        private static bool Same(GeoPosition[] a, GeoPosition[] b)
        {
            if (a == null || b == null || a.Length != b.Length)
                return false;
            for (int i = 0; i < a.Length; i++)
                if (a[i]._latitude != b[i]._latitude || a[i]._longitude != b[i]._longitude)
                    return false;
            return true;
        }

        // A filled shape on the map rather than a line (a lane's corridor): its points one closed outline, Fill inside
        // it. ((Globe map, package 3) A polygon of the game's, filled, its edge the stroke.)
        public bool Area
        {
            get => _area;
            set
            {
                if (_area == value)
                    return;
                _area = value;
                ToGlobe();
            }
        }

        private bool _area;
        private Brush _fill, _stroke;
        private float _thickness = 1;
        private bool _roundCaps;

        public Brush Fill
        {
            get => _fill;
            set
            {
                if (ReferenceEquals(_fill, value))
                    return;
                _fill = value;
                ToGlobe();
            }
        }

        public Brush Stroke
        {
            get => _stroke;
            set
            {
                if (ReferenceEquals(_stroke, value))
                    return;
                _stroke = value;
                ToGlobe();
            }
        }

        public float StrokeThickness
        {
            get => _thickness;
            set
            {
                if (_thickness == value)
                    return;
                _thickness = value;
                ToGlobe();
            }
        }

        public string StrokeDashArray
        {
            get => _dashes;
            set
            {
                if (_dashes == value)
                    return;
                _dashes = value;
                // ((Globe map, package 3) Parsed once here (GlobeLines: times the width at a render).)
                DashUnits = Core.Geo.GlobePath.DashUnits(value);
                ToGlobe();
            }
        }

        // The dash and gap in stroke widths, (0, 0) solid.
        internal (float Dash, float Gap) DashUnits { get; private set; }

        public bool StrokeDashRoundCaps
        {
            get => _roundCaps;
            set
            {
                if (_roundCaps == value)
                    return;
                _roundCaps = value;
                ToGlobe();
            }
        }

        // (CampaignUI.Detach) No line of a map taken down kept in a globe group.
        public static void Forget() => GlobeLines.Forget();
    }
}
