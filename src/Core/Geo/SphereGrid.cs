using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, package 2: outside the theatre darkened, with the edge line, and the fog of war and the land tint back
    // on the map, draped on the sphere) The meshes UI/Map/GlobeDrape lays on the game's globe, game-free and tested (GlobeSphereTests). Points on the
    // unit sphere in the game's own axes (SeaPower.LiveMap.MapUtils.SpherePoint: x = cos lat cos lon, y = sin lat, z = cos lat sin lon), so they
    // lie exactly on its terrain.
    // - Patch: a lat/lon box as a grid, a vertex at every whole multiple of the step between its edges (the game's MakeSphericalQuad's points),
    //   with the UVs of a plate-carree texture over another box (u along the longitude, v along the latitude, 0 at the south: the fog's and the
    //   tint's pixels, row 0 the south edge), so a texture larger than the theatre (the fog's north row at 78.1) is clipped to it, not squeezed.
    // - Frame: the world outside the theatre (darkened), a soft shadow just inside the edge: the flat map's edge, look F, on a sphere.
    //   (The hairline is NOT a line list: lines are never culled, and the game's map camera has no
    //   depth buffer, so the edge's far half would be drawn across the near side of the globe. By default the game's own line renderer strokes it
    //   (UI/Map/GlobeOutline, on EdgeRing's points: it clips at the horizon); only as a fallback a thin ribbon of triangles facing out
    //   (hairlineDeg > 0), which culling hides on the far side like everything else here.)
    // Longitudes are the theatre's continuous ones (90..210 in the Pacific): sine and cosine need no seam at the date line. Every triangle is
    // turned to face out (clockwise seen from outside: Unity's front face, the winding of the game's own terrain mesh), so the far side is culled
    // (the map camera has no depth buffer). Made once when the map opens, never per frame.
    public sealed class SphereMesh
    {
        // x, y, z a vertex (unit sphere); u, v a vertex (Patch only); a kind a vertex (Frame: Beyond, ShadowEdge, ShadowInner, Hairline).
        public readonly List<float> Positions = new List<float>(), Uvs = new List<float>();
        public readonly List<byte> Kinds = new List<byte>();
        // Three a triangle, facing out.
        public readonly List<int> Triangles = new List<int>();
        public int VertexCount => Positions.Count / 3;
    }

    public static class SphereGrid
    {
        public const byte Beyond = 0, ShadowEdge = 1, ShadowInner = 2, Hairline = 3;

        public static (double X, double Y, double Z) Point(double latDeg, double lonDeg)
        {
            double lat = latDeg * Math.PI / 180, lon = lonDeg * Math.PI / 180;
            return (Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), Math.Cos(lat) * Math.Sin(lon));
        }

        // `from`, every whole multiple of `step` strictly inside, `to` (the game's BuildCanonicalGrid): two meshes meeting on an edge share its points.
        public static double[] Steps(double from, double to, double step)
        {
            var list = new List<double> { from };
            for (long i = (long)Math.Ceiling(from / step); i * step < to - 1e-9; i++)
                if (i * step > from + 1e-9)
                    list.Add(i * step);
            list.Add(to);
            return list.ToArray();
        }

        // A box (the theatre's longitudes) with the UVs of a texture over the uv box.
        public static SphereMesh Patch(double south, double north, double west, double east,
                                       double uvSouth, double uvNorth, double uvWest, double uvEast, double step)
        {
            Check(south, north, west, east);
            var m = new SphereMesh();
            Grid(m, Steps(south, north, step), Steps(west, east, step), Beyond, new[] { uvSouth, uvNorth, uvWest, uvEast });
            return m;
        }

        // The world outside the box, the shadow `shadowDeg` inside it; with `hairlineDeg` > 0 (the fallback only) the hairline as a ribbon that
        // deep just inside the edge.
        public static SphereMesh Frame(double south, double north, double west, double east, double shadowDeg, double step, double hairlineDeg = 0)
        {
            Check(south, north, west, east);
            var m = new SphereMesh();
            double[] lons = Steps(west, east, step), lats = Steps(south, north, step);
            // East of the theatre round to its west, pole to pole; then above and below it.
            if (east - west < 360)
                Grid(m, Steps(-90, 90, step), Steps(east, west + 360, step), Beyond, null);
            if (north < 90)
                Grid(m, Steps(north, 90, step), lons, Beyond, null);
            if (south > -90)
                Grid(m, Steps(-90, south, step), lons, Beyond, null);
            // (Look F: a shadow 2.3 degrees deep, dark at the edge, clear inside; never deeper than half the box.)
            double half = Math.Min(north - south, east - west) / 2;
            double d = Math.Min(shadowDeg, half);
            Inside(m, south, north, west, east, lons, lats, d, ShadowEdge, ShadowInner);
            if (hairlineDeg > 0)
                Inside(m, south, north, west, east, lons, lats, Math.Min(hairlineDeg, half), Hairline, Hairline);
            return m;
        }

        // The box's edge as one closed ring from its NW corner, clockwise on the map, a point every step (a parallel is not a great circle:
        // the game's renderer draws great circles between points, so the points must be close), each point once (the ring closes back on the
        // first). The hairline's points for the game's renderer (UI/Map/GlobeOutline).
        public static List<(double Lat, double Lon)> EdgeRing(double south, double north, double west, double east, double step)
        {
            Check(south, north, west, east);
            var ring = new List<(double, double)>();
            double[] lons = Steps(west, east, step), lats = Steps(south, north, step);
            for (int k = 0; k < lons.Length; k++)
                ring.Add((north, lons[k]));
            for (int k = lats.Length - 2; k >= 0; k--)
                ring.Add((lats[k], east));
            for (int k = lons.Length - 2; k >= 0; k--)
                ring.Add((south, lons[k]));
            for (int k = 1; k < lats.Length - 1; k++)
                ring.Add((lats[k], west));
            return ring;
        }

        private static void Check(double south, double north, double west, double east)
        {
            if (!(north > south) || south < -90 || north > 90 || !(east > west) || east - west > 360)
                throw new ArgumentException($"not a theatre box: {south}..{north} / {west}..{east}");
        }

        private static void Add(SphereMesh m, double lat, double lon, byte kind)
        {
            var (x, y, z) = Point(lat, lon);
            m.Positions.Add((float)x);
            m.Positions.Add((float)y);
            m.Positions.Add((float)z);
            m.Kinds.Add(kind);
        }

        private static void Grid(SphereMesh m, double[] lats, double[] lons, byte kind, double[] uv)
        {
            int first = m.VertexCount, cols = lons.Length;
            foreach (double lat in lats)
                foreach (double lon in lons)
                {
                    Add(m, lat, lon, kind);
                    if (uv != null)
                    {
                        m.Uvs.Add((float)((lon - uv[2]) / (uv[3] - uv[2])));
                        m.Uvs.Add((float)((lat - uv[0]) / (uv[1] - uv[0])));
                    }
                }
            for (int i = 0; i < lats.Length - 1; i++)
                for (int j = 0; j < cols - 1; j++)
                {
                    int a = first + i * cols + j;
                    Triangle(m, a, a + cols, a + 1);
                    Triangle(m, a + cols, a + cols + 1, a + 1);
                }
        }

        // A band `d` deep just inside the box's four edges: the edge's points of kind `edgeKind`, the inner ones of `innerKind`.
        private static void Inside(SphereMesh m, double south, double north, double west, double east, double[] lons, double[] lats, double d,
                                   byte edgeKind, byte innerKind)
        {
            Ribbon(m, Array.ConvertAll(lons, lon => (north, lon)), Array.ConvertAll(lons, lon => (north - d, lon)), edgeKind, innerKind);
            Ribbon(m, Array.ConvertAll(lons, lon => (south, lon)), Array.ConvertAll(lons, lon => (south + d, lon)), edgeKind, innerKind);
            Ribbon(m, Array.ConvertAll(lats, lat => (lat, west)), Array.ConvertAll(lats, lat => (lat, west + d)), edgeKind, innerKind);
            Ribbon(m, Array.ConvertAll(lats, lat => (lat, east)), Array.ConvertAll(lats, lat => (lat, east - d)), edgeKind, innerKind);
        }

        // Two rows of points, the edge's and the inner, joined.
        private static void Ribbon(SphereMesh m, (double Lat, double Lon)[] edge, (double Lat, double Lon)[] inner, byte edgeKind, byte innerKind)
        {
            int first = m.VertexCount;
            for (int k = 0; k < edge.Length; k++)
            {
                Add(m, edge[k].Lat, edge[k].Lon, edgeKind);
                Add(m, inner[k].Lat, inner[k].Lon, innerKind);
            }
            for (int k = 0; k < edge.Length - 1; k++)
            {
                int a = first + 2 * k;
                Triangle(m, a, a + 1, a + 2);
                Triangle(m, a + 1, a + 3, a + 2);
            }
        }

        // ((Globe map, package 3, second part: the front line with a soft glow, which gets wider as one zooms in)
        // A glow along a line on one side of it, added to `m`: a strip from the line (vertices of `innerKind`) out to `widthDeg` of arc
        // (`outerKind`), square to the line's way in the tangent plane at each point (so as wide on the ground at 60 N as at the equator), to its
        // left for `side` +1, its right for -1. A corner's outer point on the mean of its two legs' normals.
        // ((Globe map, package 3: the glow folded and blended twice on the inside of bends) Its triangles are NOT turned to face
        // out (Triangle): each quad's two in the winding that faces out for a straight stretch on that side, so a triangle folded over on the
        // inside of a tight bend faces in and the camera's back-face cull drops it; and an outer point that would step back against the line
        // (the outer edge reversing in a bend tighter than the width) is held where the last one was, its triangles then of no area.)
        public static void LineRibbon(SphereMesh m, double[] lat, double[] lon, bool closed, double widthDeg, int side, byte innerKind, byte outerKind)
        {
            int n = Math.Min(lat?.Length ?? 0, lon?.Length ?? 0);
            if (n < 2 || !(widthDeg > 0))
                return;
            double w = widthDeg * Math.PI / 180, cosW = Math.Cos(w), sinW = Math.Sin(w);
            int first = m.VertexCount;
            var points = new (double X, double Y, double Z)[n];
            var outer = new (double X, double Y, double Z)[n];
            for (int i = 0; i < n; i++)
                points[i] = Point(lat[i], lon[i]);
            for (int i = 0; i < n; i++)
            {
                var p = points[i];
                int prev = i > 0 ? i - 1 : closed ? n - 1 : i, next = i < n - 1 ? i + 1 : closed ? 0 : i;
                // (The way at the point: from the point before to the point after, in the tangent plane.)
                double tx = points[next].X - points[prev].X, ty = points[next].Y - points[prev].Y, tz = points[next].Z - points[prev].Z;
                double along = tx * p.X + ty * p.Y + tz * p.Z;
                (tx, ty, tz) = (tx - along * p.X, ty - along * p.Y, tz - along * p.Z);
                // (Left of the way seen from outside: up x way, with up the point itself; in the game's axes (z = cos lat sin lon) that is
                // way x up, checked by GlobeLinesTests on a northbound line, whose left is west.)
                double lx = ty * p.Z - tz * p.Y, ly = tz * p.X - tx * p.Z, lz = tx * p.Y - ty * p.X;
                double length = Math.Sqrt(lx * lx + ly * ly + lz * lz);
                if (length < 1e-15)
                    (lx, ly, lz, length) = (0, 1, 0, 1);
                (lx, ly, lz) = (lx / length * side, ly / length * side, lz / length * side);
                outer[i] = (p.X * cosW + lx * sinW, p.Y * cosW + ly * sinW, p.Z * cosW + lz * sinW);
                if (i > 0)
                {
                    var o = outer[i - 1];
                    double dot = (outer[i].X - o.X) * (p.X - points[i - 1].X) + (outer[i].Y - o.Y) * (p.Y - points[i - 1].Y) + (outer[i].Z - o.Z) * (p.Z - points[i - 1].Z);
                    if (dot < 0)
                        outer[i] = o;
                }
            }
            for (int i = 0; i < n; i++)
            {
                AddXyz(m, points[i].X, points[i].Y, points[i].Z, innerKind);
                AddXyz(m, outer[i].X, outer[i].Y, outer[i].Z, outerKind);
            }
            int segments = closed ? n : n - 1;
            for (int s = 0; s < segments; s++)
            {
                int a = first + 2 * s, b = first + 2 * ((s + 1) % n);
                // (Out-facing for a straight stretch: inner, outer, next inner on the left side (outer = way x up); the mirror on the right.)
                if (side > 0)
                {
                    Fixed(m, a, a + 1, b);
                    Fixed(m, a + 1, b + 1, b);
                }
                else
                {
                    Fixed(m, a, b, a + 1);
                    Fixed(m, a + 1, b, b + 1);
                }
            }
        }

        // A triangle as wound (LineRibbon), one of no area left out.
        private static void Fixed(SphereMesh m, int a, int b, int c)
        {
            var pa = P(m, a); var pb = P(m, b); var pc = P(m, c);
            double ux = pb.X - pa.X, uy = pb.Y - pa.Y, uz = pb.Z - pa.Z, vx = pc.X - pa.X, vy = pc.Y - pa.Y, vz = pc.Z - pa.Z;
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            if (cx * cx + cy * cy + cz * cz < 1e-18)
                return;
            m.Triangles.Add(a);
            m.Triangles.Add(b);
            m.Triangles.Add(c);
        }

        private static void AddXyz(SphereMesh m, double x, double y, double z, byte kind)
        {
            m.Positions.Add((float)x);
            m.Positions.Add((float)y);
            m.Positions.Add((float)z);
            m.Kinds.Add(kind);
        }

        // One triangle turned to face out (its normal (b-a)x(c-a) away from the centre); a pole's, of no area, left out.
        private static void Triangle(SphereMesh m, int a, int b, int c)
        {
            var pa = P(m, a); var pb = P(m, b); var pc = P(m, c);
            double ux = pb.X - pa.X, uy = pb.Y - pa.Y, uz = pb.Z - pa.Z, vx = pc.X - pa.X, vy = pc.Y - pa.Y, vz = pc.Z - pa.Z;
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            if (cx * cx + cy * cy + cz * cz < 1e-18)
                return;
            if (cx * (pa.X + pb.X + pc.X) + cy * (pa.Y + pb.Y + pc.Y) + cz * (pa.Z + pb.Z + pc.Z) < 0)
                (b, c) = (c, b);
            m.Triangles.Add(a);
            m.Triangles.Add(b);
            m.Triangles.Add(c);
        }

        public static (double X, double Y, double Z) P(SphereMesh m, int i) => (m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]);
    }
}
