using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Sim
{
    // A land cell's ground (rework H1: hex cells of about 20-30 km over each front's land
    // from the heightmap, terrain from height and slope).
    internal enum FrontTerrain
    {
        Plains,
        Hills,
        Mountains,
    }

    // (Rework H1; H1b-2) What is left of H1's per-front cells once the land war moved onto the whole map's baked cells (LandMap): the terrain
    // thresholds the bake reads (tools/LandBake: Mountains at a mean of MountainMeanM or a relief of MountainReliefM, else Hills at HillMeanM
    // or HillReliefM, else Plains; slope first: the Bavarian plateau, 550 m high and flat, is plains, the Swabian Alb, 700 m, hills; their
    // numbers are in the bake's inputs hash), and the start line's geometry, which the land map's cells inside a region still start from
    // (The land starts from H1's start lines and pockets.)
    internal static class FrontMap
    {
        public const double CellKm = LandGrid.CellKm;
        public const int MountainMeanM = 900, MountainReliefM = 1000, HillMeanM = 700, HillReliefM = 300;

        // Who holds a point inside a region at the start by H1's lines and pockets: the first pocket over it, else the side on its hand of the
        // start line; null with neither (the cell's country decides: LandFronts.StartOwnerOf).
        public static string StartSideAt(LandRegionDefinition region, double lat, double lon)
        {
            foreach (FrontPocketDefinition pocket in region.pockets ?? new List<FrontPocketDefinition>())
                if (pocket.Contains(lat, lon))
                    return pocket.side;
            if (region.startLine == null)
                return null;
            return LeftOf(region.startLine.points, Frame(region), lat, lon) ? region.startLine.left : region.startLine.right;
        }

        // A region's flat frame for its line (as H1's front frame: nautical miles from the south-west corner of its area in whole degrees,
        // longitudes scaled by that latitude's cosine).
        private static (double Lat0, double Lon0, double NmPerLonDeg) Frame(LandRegionDefinition region)
        {
            double lat0 = Math.Floor(region.area.Min(p => p[0])), lon0 = Math.Floor(region.area.Min(p => p[1]));
            return (lat0, lon0, 60 * Math.Cos(lat0 * Math.PI / 180));
        }

        // On the left hand of the polyline facing along it, in the region's flat frame: by its nearest segment; at a corner nearest both its
        // segments, inside the turn only if on the inner side of both (a corner turning left), on the outer side of either (turning right);
        // past its ends, by its end segments carried on.
        private static bool LeftOf(List<double[]> points, (double Lat0, double Lon0, double NmPerLonDeg) frame, double lat, double lon)
        {
            (double X, double Y) ToXY(double a, double o) => ((o - frame.Lon0) * frame.NmPerLonDeg, (a - frame.Lat0) * 60);
            var p = ToXY(lat, lon);
            var v = points.Select(x => ToXY(x[0], x[1])).ToList();
            int best = 0;
            double bestD = double.MaxValue, bestT = 0;
            for (int i = 0; i + 1 < v.Count; i++)
            {
                double dx = v[i + 1].X - v[i].X, dy = v[i + 1].Y - v[i].Y, length2 = dx * dx + dy * dy;
                double t = length2 > 0 ? Math.Max(0, Math.Min(1, ((p.X - v[i].X) * dx + (p.Y - v[i].Y) * dy) / length2)) : 0;
                double ex = v[i].X + t * dx - p.X, ey = v[i].Y + t * dy - p.Y, d = ex * ex + ey * ey;
                if (d < bestD - 1e-12)
                {
                    bestD = d;
                    best = i;
                    bestT = t;
                }
            }
            double Cross(int i) => (v[i + 1].X - v[i].X) * (p.Y - v[i].Y) - (v[i + 1].Y - v[i].Y) * (p.X - v[i].X);
            // (At a corner: the segment ending there and the next one.)
            int corner = bestT >= 1 && best + 2 < v.Count ? best : bestT <= 0 && best > 0 ? best - 1 : -1;
            if (corner < 0)
                return Cross(best) > 0;
            double turn = (v[corner + 1].X - v[corner].X) * (v[corner + 2].Y - v[corner + 1].Y) - (v[corner + 1].Y - v[corner].Y) * (v[corner + 2].X - v[corner + 1].X);
            bool first = Cross(corner) > 0, second = Cross(corner + 1) > 0;
            return turn > 0 ? first && second : first || second;
        }
    }
}
