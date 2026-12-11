using System;
using System.Collections.Generic;
using System.Globalization;

namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, package 3: lines on the sphere) What UI/Map/GlobeLines hands the game's own line renderer for our lines, game-free and
    // tested (GlobeLinesTests):
    // - Densify: a line's points with a point at least every step along each leg's straight course in latitude and longitude (the flat map's
    //   look: between two points the game draws the great circle, which would bow a long leg, a sector border or a rail line, away from where
    //   the flat map drew it); each leg the short way round (170E to 170W crosses the date line, not the world), longitudes given -180..180 as
    //   the game takes them (GlobeOutline does the same). Done once when a line's points change, never on a pan or a zoom.
    // - DashPx: a Noesis dash array ("0.25 2.5", "6,4": lengths in stroke widths) as the game's one dash and one gap in pixels, read as the game
    //   reads its own lines' (MapPath.ParseDashUnits; MapECSBridge.SyncStroke: times the width, at least 1 px).
    // - Band: an airway's band round one leg, a box `halfNm` either side of it, in degrees (built once; the flat map's band was a line as many
    //   pixels wide, set again at every zoom).
    // - GlobeSlotLedger: which slot of the game's is which (its MapRenderContext matches slots by position).
    // ((Package 3, second part) And:
    // - Thin: a line's points less than `tolDeg` off the straight course between the points kept dropped (Douglas-Peucker, on the ground:
    //   longitudes times the cosine of the line's middle latitude). The game re-projects every point on every pan frame; the rail alone handed
    //   it about 14,500, smoothed curves whose points lie metres apart.
    // - Beside: a line moved sideways by so many nautical miles, square to its way on the ground (the front line's thin blue and red side lines).
    // - Arrowheads: small chevrons beside the stretches a side attacks across, on the attacker's side, pointing at the defender, shown
    //   zoomed in.)
    public static class GlobePath
    {
        public static (double[] Lat, double[] Lon) Thin(double[] lat, double[] lon, double tolDeg)
        {
            int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
            if (n <= 2 || !(tolDeg > 0))
                return (Copy(lat, n), Copy(lon, n));
            double sum = 0;
            for (int i = 0; i < n; i++)
                sum += lat[i];
            double k = Math.Cos(sum / n * Math.PI / 180);
            // (x on the ground in degrees of latitude, continuous from the first point: no jump at the date line.)
            var x = new double[n];
            var east = new double[n];
            for (int i = 1; i < n; i++)
                x[i] = x[i - 1] + GeoPoint.Lon180(lon[i] - lon[i - 1]) * k;
            // ((Globe map, package 3) The course is laid in one scale (k, the mean); a point's offset from it measured on the ground where the
            // point is: its east part by cos(its latitude) / k.)
            for (int i = 0; i < n; i++)
                east[i] = Math.Abs(k) > 1e-9 ? Math.Cos(lat[i] * Math.PI / 180) / k : 1;
            var keep = new bool[n];
            keep[0] = keep[n - 1] = true;
            var stack = new Stack<(int A, int B)>();
            stack.Push((0, n - 1));
            double tol2 = tolDeg * tolDeg;
            while (stack.Count > 0)
            {
                var (a, b) = stack.Pop();
                double dx = x[b] - x[a], dy = lat[b] - lat[a], length = dx * dx + dy * dy;
                int far = -1;
                double farthest = tol2;
                for (int i = a + 1; i < b; i++)
                {
                    double px = x[i] - x[a], py = lat[i] - lat[a];
                    double t = length < 1e-24 ? 0 : Math.Max(0, Math.Min(1, (px * dx + py * dy) / length));
                    double ex = (px - t * dx) * east[i], ey = py - t * dy, d = ex * ex + ey * ey;
                    if (d > farthest)
                        (farthest, far) = (d, i);
                }
                if (far < 0)
                    continue;
                keep[far] = true;
                stack.Push((a, far));
                stack.Push((far, b));
            }
            var lats = new List<double>();
            var lons = new List<double>();
            for (int i = 0; i < n; i++)
                if (keep[i])
                {
                    lats.Add(lat[i]);
                    lons.Add(lon[i]);
                }
            return (lats.ToArray(), lons.ToArray());
        }

        private static double[] Copy(double[] values, int n)
        {
            var copy = new double[n];
            if (n > 0)
                Array.Copy(values, copy, n);
            return copy;
        }

        // The left normal at point i on the ground (east, north; unit, mitred up to twice at a corner, as the flat map's strip was), from its legs.
        private static (double E, double N) LeftNormal(double[] lat, double[] lon, int i, bool closed)
        {
            int n = lat.Length;
            int prev = i > 0 ? i - 1 : closed ? n - 1 : -1, next = i < n - 1 ? i + 1 : closed ? 0 : -1;
            (double E, double N) Leg(int a, int b)
            {
                double cos = Math.Cos((lat[a] + lat[b]) / 2 * Math.PI / 180);
                double e = GeoPoint.Lon180(lon[b] - lon[a]) * cos, north = lat[b] - lat[a], length = Math.Sqrt(e * e + north * north);
                return length < 1e-12 ? (0, 0) : (-north / length, e / length);
            }
            (double E, double N) before = prev >= 0 ? Leg(prev, i) : (0, 0), after = next >= 0 ? Leg(i, next) : (0, 0);
            if (prev < 0 || before == (0, 0))
                return after;
            if (next < 0 || after == (0, 0))
                return before;
            double me = before.E + after.E, mn = before.N + after.N, m = Math.Sqrt(me * me + mn * mn);
            if (m < 1e-12)
                return after;
            (me, mn) = (me / m, mn / m);
            double c = Math.Max(0.5, me * after.E + mn * after.N);
            return (me / c, mn / c);
        }

        // The line moved `nm` to its left on the ground (negative: to its right); longitudes continuous with the line's own.
        public static (double[] Lat, double[] Lon) Beside(double[] lat, double[] lon, double nm, bool closed)
        {
            int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
            var outLat = new double[n];
            var outLon = new double[n];
            for (int i = 0; i < n; i++)
            {
                var (e, north) = n < 2 ? (0, 0) : LeftNormal(lat, lon, i, closed);
                outLat[i] = lat[i] + north * nm / 60;
                outLon[i] = lon[i] + e * nm / (60 * Math.Max(0.05, Math.Cos(lat[i] * Math.PI / 180)));
            }
            return (outLat, outLon);
        }

        // ((The re-score of package 3) The attacked stretches of a line: runs of segments with an attacker. Each stretch may bring a head of
        // its own beyond its length / spacing (the count starts again after a gap), so GlobeFront leaves that many of its cap aside.)
        public static int AttackedStretches(int points, bool closed, Func<int, int> attacker)
        {
            int segments = points < 2 ? 0 : closed ? points : points - 1, runs = 0;
            for (int s = 0; s < segments; s++)
                if (attacker(s) != 0 && (s == 0 || attacker(s - 1) == 0))
                    runs++;
            return runs;
        }

        // ((Globe map, package 3) The length (nm, on the ground) of the segments `attacker` gives a side for: GlobeFront spreads its cap of
        // arrowheads over the whole attacked front with it.)
        public static double AttackedNm(double[] lat, double[] lon, bool closed, Func<int, int> attacker)
        {
            int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
            double sum = 0;
            int segments = n < 2 ? 0 : closed ? n : n - 1;
            for (int s = 0; s < segments; s++)
            {
                if (attacker(s) == 0)
                    continue;
                int t = (s + 1) % n;
                double cos = Math.Cos((lat[s] + lat[t]) / 2 * Math.PI / 180);
                double e = GeoPoint.Lon180(lon[t] - lon[s]) * cos * 60, north = (lat[t] - lat[s]) * 60;
                sum += Math.Sqrt(e * e + north * north);
            }
            return sum;
        }

        // Chevrons along the segments `attacker` gives a side for (+1: the attacker on the line's left, -1: on its right, 0: none): one every
        // `spacingNm` along those stretches (counted on across the segments between, as the flat teeth), its tip `gapNm` off the line on the
        // attacker's side, its two wings `sizeNm` further out and `sizeNm` x 0.6 either way along; at most `most`. Each: its three points
        // (wing, tip, wing) and its segment (the caller's colour).
        public static List<(double[] Lat, double[] Lon, int Segment)> Arrowheads(double[] lat, double[] lon, bool closed, Func<int, int> attacker,
                                                                                double spacingNm, double sizeNm, double gapNm, int most)
        {
            var heads = new List<(double[], double[], int)>();
            int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
            if (n < 2 || !(spacingNm > 0))
                return heads;
            int segments = closed ? n : n - 1;
            double next = spacingNm / 2;
            for (int s = 0; s < segments && heads.Count < most; s++)
            {
                int t = (s + 1) % n;
                double cos = Math.Max(0.05, Math.Cos((lat[s] + lat[t]) / 2 * Math.PI / 180));
                double e = GeoPoint.Lon180(lon[t] - lon[s]) * cos * 60, north = (lat[t] - lat[s]) * 60, length = Math.Sqrt(e * e + north * north);
                int sign = attacker(s);
                if (length < 1e-9 || sign == 0)
                {
                    next = Math.Max(0, next - length);
                    continue;
                }
                double ue = e / length, un = north / length, ne = -un * sign, nn = ue * sign;
                for (double at = next; at <= length && heads.Count < most; at += spacingNm)
                {
                    double pe = ue * at, pn = un * at;
                    (double E, double N)[] local =
                    {
                        (pe + ne * (gapNm + sizeNm) - ue * sizeNm * 0.6, pn + nn * (gapNm + sizeNm) - un * sizeNm * 0.6),
                        (pe + ne * gapNm, pn + nn * gapNm),
                        (pe + ne * (gapNm + sizeNm) + ue * sizeNm * 0.6, pn + nn * (gapNm + sizeNm) + un * sizeNm * 0.6),
                    };
                    var hLat = new double[3];
                    var hLon = new double[3];
                    for (int k = 0; k < 3; k++)
                    {
                        hLat[k] = lat[s] + local[k].N / 60;
                        hLon[k] = lon[s] + local[k].E / 60 / cos;
                    }
                    heads.Add((hLat, hLon, s));
                }
                // (Where the next one falls past this segment's end.)
                double over = (length - next) % spacingNm;
                next = length >= next ? spacingNm - over : next - length;
            }
            return heads;
        }

        public static (double[] Lat, double[] Lon) Densify(double[] lat, double[] lon, double maxStepDeg)
        {
            int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
            if (n == 0)
                return (new double[0], new double[0]);
            var lats = new List<double>(n) { lat[0] };
            var lons = new List<double>(n) { GeoPoint.Lon180(lon[0]) };
            for (int i = 1; i < n; i++)
            {
                double dLat = lat[i] - lat[i - 1], dLon = GeoPoint.Lon180(lon[i] - lon[i - 1]);
                int steps = maxStepDeg > 0 ? (int)Math.Ceiling(Math.Max(Math.Abs(dLat), Math.Abs(dLon)) / maxStepDeg - 1e-9) : 1;
                for (int k = 1; k < steps; k++)
                {
                    double t = (double)k / steps;
                    lats.Add(lat[i - 1] + dLat * t);
                    lons.Add(GeoPoint.Lon180(lon[i - 1] + dLon * t));
                }
                // (Its end exactly as given, only wrapped.)
                lats.Add(lat[i]);
                lons.Add(GeoPoint.Lon180(lon[i]));
            }
            return (lats.ToArray(), lons.ToArray());
        }

        // (0, 0): solid. One number: a dash and a gap that long (as the game and Noesis read it); a negative one, or a gap of 0: solid.
        public static (float Dash, float Gap) DashPx(string dashes, float thickness)
        {
            var (dash, gap) = DashUnits(dashes);
            float width = Math.Max(thickness, 1f);
            return (dash * width, gap * width);
        }

        // The dash and gap in stroke widths, (0, 0) for solid (parsed once, as a line's dash array is set: BakedLine).
        public static (float Dash, float Gap) DashUnits(string dashes)
        {
            if (string.IsNullOrWhiteSpace(dashes))
                return (0, 0);
            string[] parts = dashes.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0 || !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float dash) || dash < 0)
                return (0, 0);
            float gap = dash;
            if (parts.Length > 1 && (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out gap) || gap < 0))
                return (0, 0);
            return gap <= 0 ? (0, 0) : (dash, gap);
        }

        // The box `halfNm` either side of the leg a to b: a's left, b's left, b's right, a's right (a closed outline; the game closes a polygon
        // itself). Square to the leg as the flat map drew it (straight in latitude and longitude, as Densify keeps it), its way at each end
        // taken on the ground there (the longitude's step times the cosine of that end's latitude). Longitudes continuous from a's.
        public static (double[] Lat, double[] Lon) Band(GeoPoint a, GeoPoint b, double halfNm)
        {
            double dLon = GeoPoint.Lon180(b.Lon - a.Lon), dLat = b.Lat - a.Lat;
            double Way(double lat) => (Math.Atan2(dLon * Math.Cos(lat * Math.PI / 180), dLat) * 180 / Math.PI + 360) % 360;
            double ahead = Way(a.Lat), atB = Way(b.Lat);
            GeoPoint[] corners = { GeoPoint.Offset(a, ahead - 90, halfNm), GeoPoint.Offset(b, atB - 90, halfNm), GeoPoint.Offset(b, atB + 90, halfNm), GeoPoint.Offset(a, ahead + 90, halfNm) };
            var lat = new double[4];
            var lon = new double[4];
            double from = a.Lon;
            for (int i = 0; i < 4; i++)
            {
                lat[i] = corners[i].Lat;
                lon[i] = from + GeoPoint.Lon180(corners[i].Lon - from);
            }
            return (lat, lon);
        }
    }

    // ((Globe map, package 3) One source's slots in the game's renderer, by position: the game reuses
    // the n-th slot for the n-th Polyline or Polygon asked for, re-makes it when the kind differs, and only HIDES a slot not asked for (its
    // points kept, so it is re-projected on every pan for ever). So a source of ours asks for every slot it ever opened (the high-water mark),
    // the ones it has no line for written hidden with no points, each as the kind it last had, and asks for all its polylines before all its
    // polygons. (Polylines first keeps the polylines in their slots whatever the polygons do; a
    // slot keeps its kind only while the count of polylines before it is unchanged: a polyline added or taken away moves the polygons' slots
    // (re-made once, on that change). Our sources have few polygons (the airway bands, the hovered corridor, the corps outlines' fills).)
    public sealed class GlobeSlotLedger
    {
        private readonly List<bool> _polygon = new List<bool>();

        // The most slots ever opened (since the last Reset: a new overlay, whose slots start again).
        public int HighWater => _polygon.Count;

        public void Reset() => _polygon.Clear();

        // The i-th slot opened, as a polygon or a polyline.
        public void Opened(int i, bool polygon)
        {
            if (i < _polygon.Count)
                _polygon[i] = polygon;
            else
            {
                while (_polygon.Count < i)
                    _polygon.Add(false);
                _polygon.Add(polygon);
            }
        }

        // The kind a spare slot (past the lines written this time) last had.
        public bool IsPolygon(int i) => i < _polygon.Count && _polygon[i];

        // (A source's whole walk, the game left out: the order to write its shapes in (Order), each slot recorded as opened, and
        // how many spare slots follow (to be written hidden with no points). GlobeLineGroup and GlobeShapes render by it.)
        public (int[] Order, int Spares) Walk(IReadOnlyList<bool> polygon)
        {
            int[] order = Order(polygon);
            for (int slot = 0; slot < order.Length; slot++)
                Opened(slot, polygon[order[slot]]);
            return (order, HighWater - order.Length);
        }

        // The order to write lines in: the polylines first, then the polygons, each in its own order.
        public static int[] Order(IReadOnlyList<bool> polygon)
        {
            var order = new int[polygon.Count];
            int n = 0;
            for (int pass = 0; pass < 2; pass++)
                for (int i = 0; i < polygon.Count; i++)
                    if (polygon[i] == (pass == 1))
                        order[n++] = i;
            return order;
        }
    }
}
