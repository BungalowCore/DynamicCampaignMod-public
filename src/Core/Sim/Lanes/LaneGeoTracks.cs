using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Globe map, package 3, second part: lanes
    // that share water always 1 nm apart. Zoomed out it looks as the flat map did; zoomed in close the tracks spread wider than 6 pixels. Nothing
    // is redrawn on a zoom.) A lane's track as points on the ground for the game's line renderer (UI/Map/GlobeLanes): each centreline point
    // moved across the lane's way by its offset (LaneTrack.Offsets, in tracks) times `gapNm`, capped by the water either side (LaneTracks.Room:
    // RoomLeft, RoomRight, nm), to the left of the way for a plus. The way (TanLon, TanLat, degrees) is turned into a direction on the ground
    // first, (TanLon x cos lat, TanLat) (the flat map's equal scales would push a lane running north-east
    // at 45 N off square on the sphere). Where a leg moved so would run back against its centreline's (a sharp bend inside a bundle), its point
    // is left out (not the last: the next piece starts there), as the flat map did.
    // Built when the lanes are drawn anew (Lanes.Version) or a stretch changes state (Revision), never on a zoom: there is no zoom input.
    internal static class LaneGeoTracks
    {
        public static (double[] Lat, double[] Lon) Offset(double[] lat, double[] lon, double[] units, double[] tanLon, double[] tanLat,
                                                          double[] roomLeft, double[] roomRight, double gapNm)
        {
            var (oLat, oLon, _) = OffsetFlagged(lat, lon, units, tanLon, tanLat, roomLeft, roomRight, gapNm);
            return (oLat, oLon);
        }

        // (As Offset, and for each point kept whether its track is collapsed there, by the flat map's rule
        // in nm: its offset cut by the water's cap, or no water either side. There it lies on the same line as the other
        // lanes' collapsed tracks, and only one of them is drawn (DropShared), as the flat texture drew one.)
        public static (double[] Lat, double[] Lon, bool[] Collapsed) OffsetFlagged(double[] lat, double[] lon, double[] units, double[] tanLon, double[] tanLat,
                                                                                  double[] roomLeft, double[] roomRight, double gapNm)
        {
            int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
            if (n == 0 || units?.Length != n || tanLon?.Length != n || tanLat?.Length != n)
                return (Copy(lat, n), Copy(lon, n), new bool[n]);
            bool rooms = roomLeft?.Length == n && roomRight?.Length == n;
            var ne = new double[n];
            var nn = new double[n];
            double lastE = 0, lastN = 0;
            for (int i = 0; i < n; i++)
            {
                double cos = Math.Cos(lat[i] * Math.PI / 180);
                double e = tanLon[i] * cos, north = tanLat[i], length = Math.Sqrt(e * e + north * north);
                if (length > 1e-12)
                    (lastE, lastN) = (-north / length, e / length);
                (ne[i], nn[i]) = (lastE, lastN);
            }
            // (A way unknown at the line's start: the first way found.)
            for (int i = n - 2; i >= 0; i--)
                if (ne[i] == 0 && nn[i] == 0)
                    (ne[i], nn[i]) = (ne[i + 1], nn[i + 1]);
            var oLat = new double[n];
            var oLon = new double[n];
            var collapsed = new bool[n];
            for (int i = 0; i < n; i++)
            {
                double nm = units[i] * gapNm;
                if (rooms)
                {
                    double capped = Math.Max(-roomRight[i], Math.Min(roomLeft[i], nm));
                    collapsed[i] = Math.Abs(capped - nm) > 1e-9 || roomLeft[i] == 0 && roomRight[i] == 0;
                    nm = capped;
                }
                double cos = Math.Max(0.05, Math.Cos(lat[i] * Math.PI / 180));
                oLat[i] = lat[i] + nn[i] * nm / 60;
                oLon[i] = lon[i] + ne[i] * nm / 60 / cos;
            }
            var keptLat = new List<double>(n) { oLat[0] };
            var keptLon = new List<double>(n) { oLon[0] };
            var keptCollapsed = new List<bool>(n) { collapsed[0] };
            int last = 0;
            for (int i = 1; i < n; i++)
            {
                double cos = Math.Cos((lat[i] + lat[last]) / 2 * Math.PI / 180);
                double ce = GeoPoint.Lon180(lon[i] - lon[last]) * cos, cn = lat[i] - lat[last];
                double me = GeoPoint.Lon180(oLon[i] - oLon[last]) * cos, mn = oLat[i] - oLat[last];
                if (ce * me + cn * mn < 0 && i < n - 1)
                    continue;
                keptLat.Add(oLat[i]);
                keptLon.Add(oLon[i]);
                keptCollapsed.Add(collapsed[i]);
                last = i;
            }
            return (keptLat.ToArray(), keptLon.ToArray(), keptCollapsed.ToArray());
        }

        // ((Package 3: collapsed tracks stacked into one solid, brighter line; now short dashes, the same
        // spacing rule by state) Where several lanes' collapsed tracks of one colour run on one line, only the first's leg is kept (the strokes
        // given ours first, as GlobeLanes.Set orders them): a leg both of whose ends are collapsed is keyed by its colour and its two end points
        // rounded to 1e-5 degrees (either way round), and one already taken is dropped, the stroke split there. Every other leg is kept. Each
        // piece of two points or more: its stroke's index and its points. Made when the lanes are handed over, never on a zoom.
        public static List<(int Stroke, double[] Lat, double[] Lon)> DropShared(IReadOnlyList<(double[] Lat, double[] Lon, bool[] Collapsed, uint Colour)> strokes)
        {
            var pieces = new List<(int, double[], double[])>();
            var taken = new HashSet<(uint, long, long, long, long)>();
            long R(double v) => (long)Math.Round(v * 1e5);
            for (int s = 0; s < strokes.Count; s++)
            {
                var (lat, lon, collapsed, colour) = strokes[s];
                int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
                var pLat = new List<double>();
                var pLon = new List<double>();
                for (int i = 0; i < n; i++)
                {
                    if (i > 0 && collapsed != null && collapsed.Length == n && collapsed[i - 1] && collapsed[i])
                    {
                        (long, long) a = (R(lat[i - 1]), R(GeoPoint.Lon180(lon[i - 1]))), b = (R(lat[i]), R(GeoPoint.Lon180(lon[i])));
                        if (a.CompareTo(b) > 0)
                            (a, b) = (b, a);
                        if (!taken.Add((colour, a.Item1, a.Item2, b.Item1, b.Item2)))
                        {
                            // (Already drawn by another lane: this piece ends at the leg's start, the next begins at its end.)
                            if (pLat.Count >= 2)
                                pieces.Add((s, pLat.ToArray(), pLon.ToArray()));
                            pLat.Clear();
                            pLon.Clear();
                            pLat.Add(lat[i]);
                            pLon.Add(lon[i]);
                            continue;
                        }
                    }
                    pLat.Add(lat[i]);
                    pLon.Add(lon[i]);
                }
                if (pLat.Count >= 2)
                    pieces.Add((s, pLat.ToArray(), pLon.ToArray()));
            }
            return pieces;
        }

        // (DashPx, the lanes' dash from their flat widths and spacing, removed: unused since the globe's own look
        // (UI/Map/GlobeLanes: dashes 5 px, gaps 4, 8 and 16 px by state, thin dashes).)

        private static double[] Copy(double[] values, int n)
        {
            var copy = new double[n];
            if (n > 0)
                Array.Copy(values, copy, n);
            return copy;
        }
    }
}
