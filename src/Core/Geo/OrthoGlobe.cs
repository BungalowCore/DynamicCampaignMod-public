using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Geo
{
    // ((1.0.1 sat-globe) The INTELLIGENCE window's small globe: orthographic, centred on the theatre's
    // middle, fixed (never turned: a turn would mean painting the disc again). In the panel's own units (Width x Height, 720 x 380):
    // the disc at (Cx, Cy) with radius R. Each theatre its own scale: at least the whole disc in the panel (Hold the Gap and Red Tide fill most of
    // its near side), more for a small theatre so it fills the panel (the Black Sea tutorial: the globe larger than the panel).
    // What never moves is painted once into a texture (Paint: land and sea, the graticule, the theatre's hairline and the world outside darkened,
    // as the campaign map's GlobeOutline); what changes (the passes, our groups) is drawn over it as paths (Polyline, Polygon), split at the horizon.
    internal sealed class OrthoGlobe
    {
        public const double Width = 720, Height = 380;
        // (The disc: left of the middle, the legend on its right.)
        private const double DiscCx = 318, DiscCy = 190, DiscR = 176, Fill = 0.8;

        public readonly double Lat0, Lon0, R, Cx, Cy;
        private readonly double _sin0, _cos0;
        private readonly GeoBounds _theatre;

        private OrthoGlobe(GeoBounds theatre, double lat0, double lon0, double r, double cx, double cy)
        {
            _theatre = theatre;
            Lat0 = lat0;
            Lon0 = lon0;
            R = r;
            Cx = cx;
            Cy = cy;
            _sin0 = Math.Sin(lat0 * Math.PI / 180);
            _cos0 = Math.Cos(lat0 * Math.PI / 180);
        }

        // The theatre's globe: its middle at the disc's centre, the scale that fits it (never less than the whole disc).
        public static OrthoGlobe For(GeoBounds theatre)
        {
            double lat0 = (theatre.latMin + theatre.latMax) / 2, lon0 = (theatre.lonMin + theatre.lonMax) / 2;
            var unit = new OrthoGlobe(theatre, lat0, lon0, 1, 0, 0);
            double ex = 1e-6, ey = 1e-6;
            foreach (GeoPoint p in unit.Ring())
            {
                var (x, y, _) = unit.Project(p.Lat, p.Lon);
                ex = Math.Max(ex, Math.Abs(x));
                ey = Math.Max(ey, Math.Abs(y));
            }
            // (An ocean theatre (Hold the Gap, Red Storm Rising, Island by Island, Red Tide) keeps the whole disc, as drawn: zoomed in it would gain
            // less than twice, and lose the orbits' rim to rim. A sea's (the Black Sea) is zoomed to fill the panel.)
            double fit = Math.Min(Fill * DiscCx / ex, Fill * DiscCy / ey);
            return new OrthoGlobe(theatre, lat0, lon0, fit < 2 * DiscR ? DiscR : fit, DiscCx, DiscCy);
        }

        // Where a point falls in the panel, and whether it is on the near side.
        public (double X, double Y, bool Front) Project(double lat, double lon)
        {
            double p = lat * Math.PI / 180, l = (lon - Lon0) * Math.PI / 180;
            double cp = Math.Cos(p), sp = Math.Sin(p), cl = Math.Cos(l);
            double x = cp * Math.Sin(l), y = _cos0 * sp - _sin0 * cp * cl;
            return (Cx + R * x, Cy - R * y, _sin0 * sp + _cos0 * cp * cl >= 0);
        }

        // The point under a place in the panel; false off the disc.
        public bool Inverse(double px, double py, out double lat, out double lon)
        {
            double dx = (px - Cx) / R, dy = (Cy - py) / R, rho2 = dx * dx + dy * dy;
            if (rho2 > 1)
            {
                lat = lon = 0;
                return false;
            }
            double cosc = Math.Sqrt(1 - rho2);
            lat = Math.Asin(Math.Max(-1, Math.Min(1, cosc * _sin0 + dy * _cos0))) * 180 / Math.PI;
            lon = Lon0 + Math.Atan2(dx, cosc * _cos0 - dy * _sin0) * 180 / Math.PI;
            return true;
        }

        // Inside the theatre's bounds, its longitude counted the theatre's way.
        public bool InTheatre(double lat, double lon)
        {
            double middle = (_theatre.lonMin + _theatre.lonMax) / 2;
            lon += 360 * Math.Round((middle - lon) / 360);
            return lat >= _theatre.latMin && lat <= _theatre.latMax && lon >= _theatre.lonMin && lon <= _theatre.lonMax;
        }

        // The theatre's edge, a point a degree (its parallels followed, as the campaign map's EdgeRing), closed.
        public List<GeoPoint> Ring()
        {
            var ring = new List<GeoPoint>();
            GeoBounds b = _theatre;
            int nLon = Math.Max(1, (int)Math.Ceiling(b.lonMax - b.lonMin)), nLat = Math.Max(1, (int)Math.Ceiling(b.latMax - b.latMin));
            for (int i = 0; i < nLon; i++) ring.Add(new GeoPoint(b.latMin, b.lonMin + (b.lonMax - b.lonMin) * i / nLon));
            for (int i = 0; i < nLat; i++) ring.Add(new GeoPoint(b.latMin + (b.latMax - b.latMin) * i / nLat, b.lonMax));
            for (int i = 0; i < nLon; i++) ring.Add(new GeoPoint(b.latMax, b.lonMax - (b.lonMax - b.lonMin) * i / nLon));
            for (int i = 0; i < nLat; i++) ring.Add(new GeoPoint(b.latMax - (b.latMax - b.latMin) * i / nLat, b.lonMin));
            return ring;
        }

        // --- Paths over the texture (the panel's units) ---

        // A line through `points`, lifted where it goes behind the globe; null when nothing of it shows.
        public string Polyline(IList<GeoPoint> points)
        {
            var text = new StringBuilder();
            bool pen = false;
            int drawn = 0;
            foreach (GeoPoint q in points)
            {
                var (x, y, front) = Project(q.Lat, q.Lon);
                if (!front)
                {
                    pen = false;
                    continue;
                }
                Append(text, pen ? " L " : text.Length == 0 ? "M " : " M ", x, y);
                pen = true;
                drawn++;
            }
            return drawn >= 2 ? text.ToString() : null;
        }

        // A closed shape (a swath's band: its left edge out, its right edge back), a point behind the globe pushed onto its rim (the window clips
        // the shape to the disc); null when none of it is on the near side.
        public string Polygon(IList<GeoPoint> left, IList<GeoPoint> right)
        {
            var text = new StringBuilder();
            bool any = false;
            void Add(GeoPoint q)
            {
                var (x, y, front) = Project(q.Lat, q.Lon);
                if (!front)
                {
                    double dx = x - Cx, dy = y - Cy, h = Math.Sqrt(dx * dx + dy * dy);
                    if (h > 1e-9)
                    {
                        x = Cx + dx / h * R;
                        y = Cy + dy / h * R;
                    }
                }
                any |= front;
                Append(text, text.Length == 0 ? "M " : " L ", x, y);
            }
            foreach (GeoPoint q in left) Add(q);
            for (int i = right.Count - 1; i >= 0; i--) Add(right[i]);
            return any ? text.Append(" Z").ToString() : null;
        }

        // The disc (the faint copy's clip) and the theatre's outline (the strong copy's).
        public string Disc() => string.Format(CultureInfo.InvariantCulture, "M {0:0.##},{1:0.##} A {2:0.##},{2:0.##} 0 1 1 {3:0.##},{1:0.##} A {2:0.##},{2:0.##} 0 1 1 {0:0.##},{1:0.##} Z",
                                              Cx - R, Cy, R, Cx + R);

        public string Outline()
        {
            List<GeoPoint> ring = Ring();
            return Polygon(ring, Array.Empty<GeoPoint>());
        }

        private static void Append(StringBuilder text, string verb, double x, double y) =>
            text.Append(verb).Append(x.ToString("0.#", CultureInfo.InvariantCulture)).Append(',').Append(y.ToString("0.#", CultureInfo.InvariantCulture));

        // --- The texture, painted once per theatre ---

        // What each pixel of the panel shows, `scale` pixels a panel unit, row 0 at the top: its ground (Ground*) and what lies over it (the flags).
        public const byte Background = 0, Sea = 1, Land = 2, Coast = 3, Halo = 4;
        public const byte Outside = 0x10, Grid = 0x20, Edge = 0x40, Rim = 0x80;

        // The texture's pixels a panel unit: 2 for the whole disc (its rim and graticule crisp), 1 zoomed in (the theatre's 0.05° heightmap is
        // coarser than a unit there: twice would quadruple the one-time paint for nothing).
        public static int TextureScale(double r) => r > 600 ? 1 : 2;

        // `land`: land or sea at a point (the theatre's own heightmap inside it, the world's coarse mask beyond).
        public byte[] Paint(int width, int height, double scale, Func<double, double, bool> land)
        {
            var kinds = new byte[width * height];
            for (int py = 0; py < height; py++)
            {
                double y = (py + 0.5) / scale;
                for (int px = 0; px < width; px++)
                {
                    double x = (px + 0.5) / scale;
                    if (!Inverse(x, y, out double lat, out double lon))
                    {
                        double d = Math.Sqrt((x - Cx) * (x - Cx) + (y - Cy) * (y - Cy)) - R;
                        kinds[py * width + px] = d > 1 && d < 9 ? Halo : Background;
                        continue;
                    }
                    byte k = land(lat, lon) ? Land : Sea;
                    if (!InTheatre(lat, lon))
                        k |= Outside;
                    kinds[py * width + px] = k;
                }
            }
            // The coast: a land pixel beside the sea.
            for (int py = 1; py < height - 1; py++)
                for (int px = 1; px < width - 1; px++)
                {
                    int i = py * width + px;
                    if ((kinds[i] & 0x0F) == Land && ((kinds[i - 1] & 0x0F) == Sea || (kinds[i + 1] & 0x0F) == Sea || (kinds[i - width] & 0x0F) == Sea || (kinds[i + width] & 0x0F) == Sea))
                        kinds[i] = (byte)(kinds[i] & 0xF0 | Coast);
                }
            // The graticule (15° apart, closer on a globe zoomed in), the theatre's hairline and the disc's rim: drawn as lines a pixel wide.
            double step = R < 500 ? 15 : R < 1500 ? 5 : 2, sample = Math.Max(0.05, Math.Min(1, 90 / R));
            // (Zoomed in, only the lines near enough to show: the panel's diagonal from the centre, as an angle, with room.)
            double reach = Math.Asin(Math.Min(1, 1.2 * Math.Sqrt(Width * Width + Height * Height) / R)) * 180 / Math.PI;
            double latLo = Math.Max(-90, Lat0 - reach), latHi = Math.Min(90, Lat0 + reach);
            // (A meridian meets that cap within asin(sin reach / cos lat0) of the centre's; the cap over a pole, every one.)
            double sinReach = Math.Sin(reach * Math.PI / 180), cosLat = Math.Cos(Lat0 * Math.PI / 180);
            double lonReach = sinReach >= cosLat ? 180 : Math.Asin(sinReach / cosLat) * 180 / Math.PI;
            for (double lon = -180; lon < 180; lon += step)
                if (lonReach >= 180 || Math.Abs(GeoPoint.Lon180(lon - Lon0)) <= lonReach)
                    Stroke(kinds, width, height, scale, Grid, Sampled(latLo, latHi, sample, lat => new GeoPoint(lat, lon)));
            for (double lat = -90 + step; lat < 90; lat += step)
                if (lat >= latLo && lat <= latHi)
                    Stroke(kinds, width, height, scale, Grid, Sampled(Lon0 - lonReach, Lon0 + lonReach, sample, lon => new GeoPoint(lat, lon)));
            List<GeoPoint> ring = Ring();
            ring.Add(ring[0]);
            var dense = new List<GeoPoint>();
            for (int i = 1; i < ring.Count; i++)
                foreach (GeoPoint p in Sampled(0, 1, sample / Math.Max(1e-6, Math.Max(Math.Abs(ring[i].Lat - ring[i - 1].Lat), Math.Abs(ring[i].Lon - ring[i - 1].Lon))),
                                               t => new GeoPoint(ring[i - 1].Lat + (ring[i].Lat - ring[i - 1].Lat) * t, ring[i - 1].Lon + (ring[i].Lon - ring[i - 1].Lon) * t)))
                    dense.Add(p);
            Stroke(kinds, width, height, scale, Edge, dense);
            int n = (int)Math.Ceiling(2 * Math.PI * R * scale);
            for (int i = 0; i <= n; i++)
            {
                double a = 2 * Math.PI * i / n;
                Plot(kinds, width, height, (int)Math.Floor((Cx + R * Math.Cos(a)) * scale), (int)Math.Floor((Cy + R * Math.Sin(a)) * scale), Rim);
            }
            return kinds;
        }

        private static IEnumerable<GeoPoint> Sampled(double from, double to, double step, Func<double, GeoPoint> at)
        {
            int n = Math.Max(1, (int)Math.Ceiling((to - from) / step));
            for (int i = 0; i <= n; i++)
                yield return at(from + (to - from) * i / n);
        }

        // A line through the near side's points, a pixel wide, flagged.
        private void Stroke(byte[] kinds, int width, int height, double scale, byte flag, IEnumerable<GeoPoint> points)
        {
            bool pen = false;
            double lx = 0, ly = 0;
            foreach (GeoPoint q in points)
            {
                var (x, y, front) = Project(q.Lat, q.Lon);
                x *= scale;
                y *= scale;
                if (front && pen)
                {
                    int steps = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(x - lx), Math.Abs(y - ly))));
                    if (steps < 4000)
                        for (int s = 1; s <= steps; s++)
                            Plot(kinds, width, height, (int)Math.Floor(lx + (x - lx) * s / steps), (int)Math.Floor(ly + (y - ly) * s / steps), flag);
                }
                else if (front)
                    Plot(kinds, width, height, (int)Math.Floor(x), (int)Math.Floor(y), flag);
                pen = front;
                lx = x;
                ly = y;
            }
        }

        private static void Plot(byte[] kinds, int width, int height, int x, int y, byte flag)
        {
            if (x >= 0 && y >= 0 && x < width && y < height)
                kinds[y * width + x] |= flag;
        }
    }
}
