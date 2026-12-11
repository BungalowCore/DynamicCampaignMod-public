using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Geo
{
    // The longitudes of a line drawn on the game's map from a first point. The map shifts a whole polyline by its first point's
    // offset alone and projects linearly (MapPath.GetLongitudeOffset), so after that first point, given in -180..180, every point
    // must be counted on from it, never wrapped back: from Pearl Harbor (-158), Yokosuka (139.7) is drawn as -220.3, west across
    // the date line, not east round the world (0.22.1; Game/Mirror/GameGeo.PositionAlong builds them unwrapped).
    internal static class RouteLine
    {
        // `p`'s longitude counted on from `from`'s game longitude: within 180° of it, whatever turn either is given in.
        public static double LonAlong(GeoPoint from, GeoPoint p)
        {
            double start = GeoPoint.Lon180(from.Lon);
            return p.Lon + 360 * GeoPoint.TurnNearest(p.Lon, start);
        }

        // A route's points from `from`, each counted on from the one before (so a long route that goes on past 180° more
        // than once, or a point given in another turn, stays one unbroken line).
        public static List<double> Longitudes(GeoPoint from, IEnumerable<GeoPoint> points)
        {
            var lons = new List<double>();
            double previous = GeoPoint.Lon180(from.Lon);
            foreach (GeoPoint p in points)
            {
                double lon = p.Lon + 360 * GeoPoint.TurnNearest(p.Lon, previous);
                lons.Add(lon);
                previous = lon;
            }
            return lons;
        }

        // The turn of the map a point is drawn in: its game longitude less its own, in whole turns. A group's route line is
        // rebuilt when this changes (it crossed 180°), since the line's first point (the group) jumps a turn then.
        public static int Turn(GeoPoint p) => (int)Math.Round((GeoPoint.Lon180(p.Lon) - p.Lon) / 360.0);
    }
}
