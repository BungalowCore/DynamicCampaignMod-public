using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, package 3, second part: hover on the globe) How far the cursor's point is from a line, on the
    // sphere: to each great-circle leg the distance across it where the point falls beside the leg, else to the nearer end. Our lines' tips (the
    // sea lanes, the front line, the land plans) on the globe measure with this in nautical miles, against a tolerance of 8 screen pixels in
    // metres at the cursor (UI/Map/GlobeLines.HoverNm): the flat pixel tests assumed equal scales everywhere. Game-free and tested (GlobeLinesTests).
    public static class GlobeHit
    {
        private const double NmPerRadian = 180 * 60 / Math.PI;

        // A point's unit vector (worked out once a hover by the callers).
        public static (double X, double Y, double Z) Unit(double lat, double lon)
        {
            double a = lat * Math.PI / 180, b = lon * Math.PI / 180;
            return (Math.Cos(a) * Math.Cos(b), Math.Cos(a) * Math.Sin(b), Math.Sin(a));
        }

        private static double Angle((double X, double Y, double Z) u, (double X, double Y, double Z) v)
        {
            double cx = u.Y * v.Z - u.Z * v.Y, cy = u.Z * v.X - u.X * v.Z, cz = u.X * v.Y - u.Y * v.X;
            return Math.Atan2(Math.Sqrt(cx * cx + cy * cy + cz * cz), u.X * v.X + u.Y * v.Y + u.Z * v.Z);
        }

        // The distance (nm) from p to the great-circle leg a-b.
        public static double LegNm(GeoPoint p, GeoPoint a, GeoPoint b) => LegNm(Unit(p.Lat, p.Lon), a, b);

        // As LegNm, the point given as its unit vector (Unit).
        public static double LegNm((double X, double Y, double Z) P, GeoPoint a, GeoPoint b)
        {
            var A = Unit(a.Lat, a.Lon);
            var B = Unit(b.Lat, b.Lon);
            double nx = A.Y * B.Z - A.Z * B.Y, ny = A.Z * B.X - A.X * B.Z, nz = A.X * B.Y - A.Y * B.X;
            double nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            double ends = Math.Min(Angle(P, A), Angle(P, B)) * NmPerRadian;
            if (nl < 1e-15)
                return ends;
            (nx, ny, nz) = (nx / nl, ny / nl, nz / nl);
            double side = P.X * nx + P.Y * ny + P.Z * nz;
            // (The point's foot on the leg's great circle; beside the leg only if the foot lies between its ends.)
            double fx = P.X - side * nx, fy = P.Y - side * ny, fz = P.Z - side * nz, fl = Math.Sqrt(fx * fx + fy * fy + fz * fz);
            if (fl < 1e-15)
                return ends;
            var F = (fx / fl, fy / fl, fz / fl);
            double ab = Angle(A, B);
            if (Math.Abs(Angle(A, F) + Angle(F, B) - ab) > 1e-9)
                return ends;
            return Math.Asin(Math.Min(1, Math.Abs(side))) * NmPerRadian;
        }

        // The distance (nm) from p to the nearest leg of a line (its points in order); MaxValue for fewer than two points.
        public static double LineNm(GeoPoint p, IReadOnlyList<GeoPoint> points, bool closed = false)
        {
            double best = double.MaxValue;
            int n = points?.Count ?? 0;
            var P = Unit(p.Lat, p.Lon);
            for (int i = 1; i < n; i++)
                best = Math.Min(best, LegNm(P, points[i - 1], points[i]));
            if (closed && n > 2)
                best = Math.Min(best, LegNm(P, points[n - 1], points[0]));
            return best;
        }

        // The index of the nearest of several lines within `toleranceNm`, -1 if none.
        public static int Nearest(GeoPoint p, IReadOnlyList<IReadOnlyList<GeoPoint>> lines, double toleranceNm)
        {
            int found = -1;
            double best = toleranceNm;
            for (int i = 0; i < lines.Count; i++)
            {
                double nm = LineNm(p, lines[i]);
                if (nm <= best)
                    (best, found) = (nm, i);
            }
            return found;
        }
    }
}
