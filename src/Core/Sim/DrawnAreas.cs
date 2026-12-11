using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.24: custom patrol routes) The geometry of an area the player drew for a Patrol, Hunt, Cap or Search
    // (GroupMission.Area: 3 to 12 corners, in order round it, longitudes continuous). Worked flat, in nm, round the corners' mean
    // (an area is some hundreds of miles across at most; the date line is no matter, the longitudes run on: Continuous makes
    // them so whatever turn the corners are given in, 0.24.1).
    internal static class DrawnAreas
    {
        public const int MinCorners = 3, MaxCorners = 12;
        // Smaller than this (nm2: 5 by 5 nm) is no area: the corners lie on a line, or on each other.
        public const double MinSizeNm2 = 25;

        // Whether the mission goes round a drawn area (else the square round its point).
        public static bool Is(GroupMission mission) => mission?.Area != null && mission.Area.Count >= MinCorners;

        // (0.24.1, B5) The corners with each counted on from the one before, within 180° of it, whatever turn it is given in: a
        // corner handed back by the game at -178 after one at 179 is 182. The first keeps its longitude. Longitudes that already
        // run on are unchanged. Without this, a corner in the other turn would put the centre and the size half a world away.
        public static List<GeoPoint> Continuous(IReadOnlyList<GeoPoint> area)
        {
            var corners = new List<GeoPoint>(area.Count);
            foreach (GeoPoint p in area)
                corners.Add(corners.Count == 0 ? p : new GeoPoint(p.Lat, p.Lon + 360 * GeoPoint.TurnNearest(p.Lon, corners[corners.Count - 1].Lon)));
            return corners;
        }

        // Why the corners can't be an area; null when they can.
        public static string Refused(IReadOnlyList<GeoPoint> area)
        {
            if (area == null || area.Count < MinCorners)
                return $"An area needs {MinCorners} corners at least.";
            if (area.Count > MaxCorners)
                return $"An area has {MaxCorners} corners at most.";
            return SizeNm2(Continuous(area)) < MinSizeNm2 ? "That area is too small." : null;
        }

        // The corners' mean: where its point (the mission's Point) is.
        public static GeoPoint Centre(IReadOnlyList<GeoPoint> area) =>
            new GeoPoint(area.Average(p => p.Lat), area.Average(p => p.Lon));

        // nm from `origin`: east, north.
        private static (double X, double Y) Flat(GeoPoint origin, GeoPoint p) =>
            ((p.Lon - origin.Lon) * 60 * Math.Cos(origin.Lat * Math.PI / 180), (p.Lat - origin.Lat) * 60);

        public static double SizeNm2(IReadOnlyList<GeoPoint> area)
        {
            GeoPoint origin = Centre(area);
            var flat = area.Select(p => Flat(origin, p)).ToList();
            double twice = 0;
            for (int i = 0; i < flat.Count; i++)
            {
                var (x1, y1) = flat[i];
                var (x2, y2) = flat[(i + 1) % flat.Count];
                twice += x1 * y2 - x2 * y1;
            }
            return Math.Abs(twice) / 2;
        }

        // The half side of the square of the same size (the mission's AreaNm: its size in the Guide and the menus).
        public static double HalfSideNm(IReadOnlyList<GeoPoint> area) => Math.Sqrt(SizeNm2(area)) / 2;

        // How far beyond its edge a hunt reaches (0.24, default): the square's reach is 3 half sides from its centre, 2 half
        // sides beyond its edge, so 2 x (the square root of the area / 2) here.
        public static double MarginNm(IReadOnlyList<GeoPoint> area) => 2 * HalfSideNm(area);

        // 0 for a point inside, else its distance to the nearest edge (nm).
        public static double OutsideNm(IReadOnlyList<GeoPoint> area, GeoPoint at)
        {
            GeoPoint origin = Centre(area);
            var (px, py) = Flat(origin, at);
            return OutsideFlat(area.Select(p => Flat(origin, p)).ToList(), px, py);
        }

        private static double OutsideFlat(List<(double X, double Y)> flat, double px, double py)
        {
            bool inside = false;
            double nearest = double.MaxValue;
            for (int i = 0, j = flat.Count - 1; i < flat.Count; j = i++)
            {
                var (xi, yi) = flat[i];
                var (xj, yj) = flat[j];
                if (yi > py != yj > py && px < (xj - xi) * (py - yi) / (yj - yi) + xi)
                    inside = !inside;
                nearest = Math.Min(nearest, ToSegment(px, py, xi, yi, xj, yj));
            }
            return inside ? 0 : nearest;
        }

        private static double ToSegment(double px, double py, double x1, double y1, double x2, double y2)
        {
            double dx = x2 - x1, dy = y2 - y1, length2 = dx * dx + dy * dy;
            double t = length2 < 1e-9 ? 0 : Math.Max(0, Math.Min(1, ((px - x1) * dx + (py - y1) * dy) / length2));
            double cx = x1 + t * dx - px, cy = y1 + t * dy - py;
            return Math.Sqrt(cx * cx + cy * cy);
        }

        // The corners as one round makes them: all of them in their order, from the one nearest `from`.
        public static List<GeoPoint> Round(IReadOnlyList<GeoPoint> area, GeoPoint from)
        {
            int first = 0;
            for (int i = 1; i < area.Count; i++)
                if (GeoPoint.DistanceNm(area[i], from) < GeoPoint.DistanceNm(area[first], from))
                    first = i;
            return Enumerable.Range(0, area.Count).Select(i => area[(first + i) % area.Count]).ToList();
        }

        // The edge of a hunt's reach (every point within MarginNm of the area), for the map: found along rays from the centre.
        public static List<GeoPoint> ReachOutline(IReadOnlyList<GeoPoint> area)
        {
            const int rays = 48;
            GeoPoint centre = Centre(area);
            double margin = MarginNm(area), far = area.Max(p => GeoPoint.DistanceNm(centre, p)) + margin;
            var flat = area.Select(p => Flat(centre, p)).ToList();
            var outline = new List<GeoPoint>();
            for (int i = 0; i < rays; i++)
            {
                double bearing = 360.0 * i / rays, near = 0, away = far;
                double sin = Math.Sin(bearing * Math.PI / 180), cos = Math.Cos(bearing * Math.PI / 180);
                for (int step = 0; step < 14; step++)
                {
                    double mid = (near + away) / 2;
                    if (OutsideFlat(flat, mid * sin, mid * cos) <= margin)
                        near = mid;
                    else
                        away = mid;
                }
                outline.Add(GeoPoint.Offset(centre, bearing, near));
            }
            return outline;
        }
    }
}
