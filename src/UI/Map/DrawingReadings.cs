using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Game.Mirror;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Map
{
    // (Game 0.9) What a ruler and a range ring read on the campaign map.
    //
    // The game works a ruler's distance, heading and middle and a ring's radius out with its battle geometry (GeoPosition.GetDistance,
    // HeadingRangeMeters, VectorBetween: RulerDrawing's StartPoint and EndPoint, RingDrawing.Update). Since 0.9 that geometry is the
    // Lambert projection of the last mission loaded, which the game leaves in place as the mission unloads: on the campaign map a ruler
    // would be measured in the last battle's projection, wherever on the map it lies, and read otherwise after every battle; a ring's
    // radius, which its template draws in degrees on the campaign map's flat sheet, would no longer pass through the point clicked.
    //
    // The campaign's own, from DrawingTools.Frame after the game's:
    // - a ruler's distance is the great-circle distance between its ends and its heading the bearing from its start, as every distance
    //   and bearing of the campaign (GeoPoint); its label sits in the middle of the line as it is drawn;
    // - a ring's radius is the flat-sheet distance in degrees from its centre to the point clicked, as the game drew it until 0.8.7
    //   (GeoPosition.GetDistanceInDeg), so the ring passes through that point.
    // Set only when the drawing's points moved or the game set its own again: nothing is raised on a frame where nothing changed.
    // The setters the game keeps private are reached once, as delegates; without them the game's own readings stand, told once.
    //
    // ((The range ring showed no circle) On the globe the game's own line renderer draws the ring, the ruler's
    // line and the area (DrawingTools.OnGlobe hands it the drawing layer), and it draws the ring from 128 points the game works out in the
    // last battle's grid (RingDrawing.WriteGeometry -> GeoPosition.GridCircle): away from that battle's area, or with the flat-sheet radius
    // above, not a ring through the point clicked. Circle writes the campaign's own points instead (Core/Geo/RangeRing: the great-circle
    // distance centre to edge, the first point the edge itself) into the ring's private list and marks it for one render; only when its
    // centre or edge moved or the game wrote its own again. Called after every WriteGeometry of the game (Game/Patches/RingCirclePatch: the
    // ring being dragged too) and from DrawingTools.Frame for the finished rings (a few compares a ring). Without the game's list the ring
    // is left to the game's own Update (Ring answers false), told once. And on the globe a ruler's label sits at the middle of its great
    // circle, the line the game draws there.
    internal static class DrawingReadings
    {
        private sealed class Reading
        {
            public double Lat1, Lon1, Lat2, Lon2, Nm, MidLat, MidLon;
            public float Deg;
            public bool Made, Globe;
        }

        // A ring's circle as last written here: its centre and edge, and two of the points written (to see the game's own written over them).
        private sealed class Circled
        {
            public double CentreLat, CentreLon, EdgeLat, EdgeLon, FirstLat, FirstLon, QuarterLat, QuarterLon;
            public bool Made;
        }

        private static readonly ConditionalWeakTable<RulerDrawing, Reading> Rulers = new ConditionalWeakTable<RulerDrawing, Reading>();
        private static readonly ConditionalWeakTable<RingDrawing, Circled> Rings = new ConditionalWeakTable<RingDrawing, Circled>();
        private static Action<RulerDrawing, float> _setHeading;
        private static Action<RulerDrawing, GeoPosition> _setMidPoint;
        private static Action<RingDrawing, float> _setRadius;
        private static AccessTools.FieldRef<RingDrawing, List<GeoPosition>> _vertices;
        private static bool _tried, _ready, _failedTold, _circleTried, _circleFailedTold;

        // A ruler's readings put right, after the game's own Update.
        public static void Ruler(RulerDrawing ruler)
        {
            if (ruler == null || !Ready())
                return;
            GeoPosition a = ruler.StartPoint, b = ruler.EndPoint;
            Reading r = Rulers.GetOrCreateValue(ruler);
            bool globe = GlobeMap.On;
            if (!r.Made || r.Globe != globe || r.Lat1 != a._latitude || r.Lon1 != a._longitude || r.Lat2 != b._latitude || r.Lon2 != b._longitude)
            {
                (r.Lat1, r.Lon1, r.Lat2, r.Lon2, r.Made, r.Globe) = (a._latitude, a._longitude, b._latitude, b._longitude, true, globe);
                var from = new GeoPoint(a._latitude, a._longitude);
                var to = new GeoPoint(b._latitude, b._longitude);
                r.Nm = GeoPoint.DistanceNm(from, to);
                r.Deg = r.Nm < 1e-6 ? 0f : (float)GeoPoint.BearingDeg(from, to);
                // (On the globe the line drawn is the great circle: its middle. On the black map of a globe not
                // made, the flat sheet's straight line: the mean, as before.)
                if (globe && r.Nm >= 1e-6)
                {
                    GeoPoint middle = GeoPoint.Midpoint(from, to);
                    (r.MidLat, r.MidLon) = (middle.Lat, middle.Lon);
                }
                else
                    (r.MidLat, r.MidLon) = ((a._latitude + b._latitude) / 2, (a._longitude + b._longitude) / 2);
            }
            if (Math.Abs(ruler.Distance - r.Nm) > 1e-9)
                ruler.Distance = r.Nm;
            if (Math.Abs(ruler.Heading - r.Deg) > 1e-4f)
                _setHeading(ruler, r.Deg);
            GeoPosition mid = ruler.MidPoint;
            if (Math.Abs(mid._latitude - r.MidLat) > 1e-9 || Math.Abs(mid._longitude - r.MidLon) > 1e-9)
                _setMidPoint(ruler, GameGeo.Unwrapped(r.MidLat, r.MidLon));
        }

        // A ring updated in the game's stead (its centre followed, its radius the flat-sheet one). False: not done here, the game's Update is to run.
        // (On the globe its circle too (Circle); without the game's list of points there, the game's own Update.)
        public static bool Ring(RingDrawing ring)
        {
            if (ring?.Center == null || ring.Extremis == null || !Ready())
                return false;
            bool globe = GlobeMap.On;
            if (globe && !CircleReady())
                return false;
            GeoPosition centre = ring.Center.SnapPosition, edge = ring.Extremis.SnapPosition, was = ring.CenterPoint;
            if (was._latitude != centre._latitude || was._longitude != centre._longitude)
                ring.CenterPoint = centre;
            double lat = edge._latitude - centre._latitude, lon = edge._longitude - centre._longitude;
            float radius = (float)Math.Sqrt(lat * lat + lon * lon);
            if (Math.Abs(ring.Radius - radius) > 1e-7f)
                _setRadius(ring, radius);
            if (globe)
                Circle(ring);
            return true;
        }

        // (The ring's points on the globe, the campaign's own (Core/Geo/RangeRing), written over the game's when
        // its centre or edge moved or the game wrote its own again; nothing done, and nothing made, when neither did. Only with the globe up
        // (the black map draws the ring by its radius, as before). Never throws: a failure leaves the game's points, told once.
        public static void Circle(RingDrawing ring)
        {
            if (!GlobeMap.On || ring?.Center == null || ring.Extremis == null || !CircleReady())
                return;
            try
            {
                List<GeoPosition> vertices = _vertices(ring);
                if (vertices == null)
                    return;
                GeoPosition centre = ring.Center.SnapPosition, edge = ring.Extremis.SnapPosition;
                Circled c = Rings.GetOrCreateValue(ring);
                bool same = c.Made && c.CentreLat == centre._latitude && c.CentreLon == centre._longitude && c.EdgeLat == edge._latitude && c.EdgeLon == edge._longitude;
                // (The game's own written over ours since: its first point is due north of the centre, ours the edge.)
                if (same && (vertices.Count == 0 && double.IsNaN(c.FirstLat)
                             || vertices.Count == RangeRing.Vertices && vertices[0]._latitude == c.FirstLat && vertices[0]._longitude == c.FirstLon
                             && vertices[RangeRing.Vertices / 4]._latitude == c.QuarterLat && vertices[RangeRing.Vertices / 4]._longitude == c.QuarterLon))
                    return;
                (c.CentreLat, c.CentreLon, c.EdgeLat, c.EdgeLon, c.Made) = (centre._latitude, centre._longitude, edge._latitude, edge._longitude, true);
                var from = new GeoPoint(centre._latitude, centre._longitude);
                var to = new GeoPoint(edge._latitude, edge._longitude);
                double nm = RangeRing.RadiusNm(from, to);
                vertices.Clear();
                if (nm < 1e-6)
                    // (No radius yet, the first click: no ring, as the game's.)
                    c.FirstLat = c.FirstLon = c.QuarterLat = c.QuarterLon = double.NaN;
                else
                {
                    double bearing = GeoPoint.BearingDeg(from, to);
                    for (int i = 0; i < RangeRing.Vertices; i++)
                    {
                        GeoPoint at = RangeRing.Vertex(from, nm, bearing, i);
                        vertices.Add(GameGeo.Unwrapped(at.Lat, at.Lon));
                    }
                    (c.FirstLat, c.FirstLon) = (vertices[0]._latitude, vertices[0]._longitude);
                    (c.QuarterLat, c.QuarterLon) = (vertices[RangeRing.Vertices / 4]._latitude, vertices[RangeRing.Vertices / 4]._longitude);
                }
                ring.MarkDirty();
            }
            catch (Exception e)
            {
                CircleFailed(e.Message);
            }
        }

        // The game's private list of a ring's points, reached once.
        private static bool CircleReady()
        {
            if (_circleTried)
                return _vertices != null;
            _circleTried = true;
            try
            {
                if (AccessTools.Field(typeof(RingDrawing), "_vertices")?.FieldType != typeof(List<GeoPosition>))
                    CircleFailed("RingDrawing._vertices is not a list of positions");
                else
                    _vertices = AccessTools.FieldRefAccess<RingDrawing, List<GeoPosition>>("_vertices");
            }
            catch (Exception e)
            {
                CircleFailed(e.Message);
            }
            return _vertices != null;
        }

        private static void CircleFailed(string why)
        {
            _vertices = null;
            if (_circleFailedTold)
                return;
            _circleFailedTold = true;
            Plugin.Log.LogWarning($"Map drawings: a range ring's circle left as the game works it out ({why}); on the globe it may not pass through the point clicked.");
        }

        private static bool Ready()
        {
            if (_tried)
                return _ready;
            _tried = true;
            try
            {
                MethodInfo heading = AccessTools.PropertySetter(typeof(RulerDrawing), "Heading"), mid = AccessTools.PropertySetter(typeof(RulerDrawing), "MidPoint"),
                           radius = AccessTools.PropertySetter(typeof(RingDrawing), "Radius");
                if (heading == null || mid == null || radius == null)
                {
                    Failed("RulerDrawing.Heading, MidPoint or RingDrawing.Radius has no setter");
                    return false;
                }
                _setHeading = (Action<RulerDrawing, float>)Delegate.CreateDelegate(typeof(Action<RulerDrawing, float>), heading);
                _setMidPoint = (Action<RulerDrawing, GeoPosition>)Delegate.CreateDelegate(typeof(Action<RulerDrawing, GeoPosition>), mid);
                _setRadius = (Action<RingDrawing, float>)Delegate.CreateDelegate(typeof(Action<RingDrawing, float>), radius);
                _ready = true;
            }
            catch (Exception e)
            {
                Failed(e.Message);
            }
            return _ready;
        }

        private static void Failed(string why)
        {
            _ready = false;
            if (_failedTold)
                return;
            _failedTold = true;
            Plugin.Log.LogWarning($"Map drawings: a ruler's and a ring's readings left as the game works them out ({why}); they may differ after a battle.");
        }
    }
}
