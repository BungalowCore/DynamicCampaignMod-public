using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

// ((Globe map, package 2: outside the theatre darkened, with the edge line, and the fog of war and the land tint back on
// the map) The meshes UI/Map/GlobeDrape lays on the game's globe (Core/Geo/SphereGrid): points on the game's sphere, the fog's and the tint's
// UVs (clipped, across the date line), every triangle facing out (the map camera culls back faces and has no depth buffer), the darkened
// world exactly the outside of the theatre with no seam at 180 degrees, the hairline's ring (the game's line renderer strokes it) and the
// fallback ribbon on the edge.
internal static class GlobeSphereTests
{
    // The shipped theatres (campaign.json "bounds"): the two Pacific campaigns, the two Atlantic ones, the Black Sea tutorial.
    private static readonly (string Name, double S, double N, double W, double E)[] Theatres =
    {
        ("Pacific", -47, 62, 90, 210), ("Atlantic", 29.5, 78, -80, 45), ("Black Sea", 38, 48, 24, 46),
    };

    private static void Near((double X, double Y, double Z) got, (double X, double Y, double Z) want, double tolerance, string what) =>
        Assert.True(Math.Abs(got.X - want.X) < tolerance && Math.Abs(got.Y - want.Y) < tolerance && Math.Abs(got.Z - want.Z) < tolerance,
                    $"{what}: ({got.X:0.######}, {got.Y:0.######}, {got.Z:0.######}), not ({want.X}, {want.Y}, {want.Z})");

    // The game's SpherePoint axes: x = cos lat cos lon, y = sin lat (north up), z = cos lat sin lon; 200 E is 160 W.
    public static void PointIsTheGamesSpherePoint()
    {
        Near(SphereGrid.Point(0, 0), (1, 0, 0), 1e-12, "0/0");
        Near(SphereGrid.Point(0, 90), (0, 0, 1), 1e-12, "0/90E");
        Near(SphereGrid.Point(90, 37), (0, 1, 0), 1e-12, "the north pole");
        Near(SphereGrid.Point(10, 200), SphereGrid.Point(10, -160), 1e-12, "the date line: 200E is 160W");
    }

    // Every whole degree between the edges, the edges themselves kept (a half-degree edge too), strictly increasing.
    public static void StepsMeetAtTheEdges()
    {
        double[] pacific = SphereGrid.Steps(-47, 62, 1), atlantic = SphereGrid.Steps(29.5, 78, 1), lons = SphereGrid.Steps(90, 210, 1);
        Assert.True(pacific.Length == 110 && pacific[0] == -47 && pacific[pacific.Length - 1] == 62, $"Pacific latitudes: {pacific.Length}");
        Assert.True(atlantic.Length == 50 && atlantic[0] == 29.5 && atlantic[1] == 30 && atlantic[48] == 77 && atlantic[49] == 78, $"Atlantic latitudes: {atlantic.Length}");
        Assert.True(lons.Length == 121, $"Pacific longitudes: {lons.Length}");
        foreach (double[] steps in new[] { pacific, atlantic, lons })
            for (int k = 1; k < steps.Length; k++)
                Assert.True(steps[k] > steps[k - 1], "strictly increasing");
    }

    // The fog's and the tint's UVs: u along the longitude, v along the latitude from the south (the textures' row 0), across the date line
    // with no jump; a texture larger than the theatre (the fog's north row at 78.1) clipped, not squeezed.
    public static void PatchUvsAreTheTextures()
    {
        SphereMesh p = SphereGrid.Patch(-47, 62, 90, 210, -47, 62, 90, 210, 1);
        Assert.True(p.VertexCount == 13310 && p.Uvs.Count == 2 * p.VertexCount, $"Pacific patch: {p.VertexCount} vertices");
        int Find(SphereMesh m, double lat, double lon)
        {
            var want = SphereGrid.Point(lat, lon);
            for (int i = 0; i < m.VertexCount; i++)
            {
                var v = SphereGrid.P(m, i);
                if (Math.Abs(v.X - want.X) < 1e-6 && Math.Abs(v.Y - want.Y) < 1e-6 && Math.Abs(v.Z - want.Z) < 1e-6)
                    return i;
            }
            return -1;
        }
        int sw = Find(p, -47, 90), ne = Find(p, 62, 210);
        Assert.True(sw >= 0 && Math.Abs(p.Uvs[2 * sw]) < 1e-6 && Math.Abs(p.Uvs[2 * sw + 1]) < 1e-6, "the SW corner at uv (0, 0)");
        Assert.True(ne >= 0 && Math.Abs(p.Uvs[2 * ne] - 1) < 1e-6 && Math.Abs(p.Uvs[2 * ne + 1] - 1) < 1e-6, "the NE corner at uv (1, 1)");
        // (Every vertex on the 180th meridian, found by position (x = -cos lat, z = 0), has u = 0.75: no seam.)
        int onDateLine = 0;
        for (int i = 0; i < p.VertexCount; i++)
        {
            var v = SphereGrid.P(p, i);
            double cosLat = Math.Sqrt(v.X * v.X + v.Z * v.Z);
            if (cosLat > 1e-3 && Math.Abs(v.Z) < 1e-6 && v.X < 0)
            {
                onDateLine++;
                Assert.True(Math.Abs(p.Uvs[2 * i] - 0.75) < 1e-6, $"u at 180 = {p.Uvs[2 * i]}");
            }
        }
        Assert.True(onDateLine == 110, $"one vertex a degree of latitude on the date line: {onDateLine}");
        SphereMesh clipped = SphereGrid.Patch(29.5, 78, -80, 45, 29.5, 78.1, -80, 45, 1);
        float top = Enumerable.Range(0, clipped.VertexCount).Max(i => clipped.Uvs[2 * i + 1]);
        Assert.InRange(top, 0.99793, 0.99795, "the Atlantic fog's top row: (78 - 29.5) / 48.6");
    }

    private static double Facing(SphereMesh m, int k)
    {
        var a = SphereGrid.P(m, m.Triangles[k]); var b = SphereGrid.P(m, m.Triangles[k + 1]); var c = SphereGrid.P(m, m.Triangles[k + 2]);
        double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
        return cx * (a.X + b.X + c.X) + cy * (a.Y + b.Y + c.Y) + cz * (a.Z + b.Z + c.Z);
    }

    // Every triangle faces out (its normal (b-a)x(c-a) away from the centre: the winding of the game's terrain) and has an area.
    public static void EveryTriangleFacesOut()
    {
        var meshes = new List<(string, SphereMesh)> { ("Pacific patch", SphereGrid.Patch(-47, 62, 90, 210, -47, 62, 90, 210, 1)),
                                                      ("whole sphere", SphereGrid.Patch(-90, 90, -180, 180, -90, 90, -180, 180, 2)) };
        foreach (var t in Theatres)
            meshes.Add(($"{t.Name} frame", SphereGrid.Frame(t.S, t.N, t.W, t.E, 2.3, 1, 0.06)));
        foreach (var (name, m) in meshes)
        {
            Assert.True(m.Triangles.Count > 0 && m.Triangles.Count % 3 == 0, $"{name}: triangles");
            for (int k = 0; k < m.Triangles.Count; k += 3)
                Assert.True(Facing(m, k) > 0, $"{name}: triangle {k / 3} faces in or has no area");
        }
    }

    // A point brought to the theatre's longitudes (west .. west + 360).
    private static (double Lat, double Lon) Geo((double X, double Y, double Z) p, double west)
    {
        double r = Math.Sqrt(p.X * p.X + p.Y * p.Y + p.Z * p.Z);
        double lat = Math.Asin(p.Y / r) * 180 / Math.PI, lon = Math.Atan2(p.Z, p.X) * 180 / Math.PI;
        while (lon < west - 1e-9)
            lon += 360;
        while (lon >= west + 360 - 1e-9)
            lon -= 360;
        return (lat, lon);
    }

    private static (double Lat, double Lon) Centroid(SphereMesh m, int k, double west)
    {
        var a = SphereGrid.P(m, m.Triangles[k]); var b = SphereGrid.P(m, m.Triangles[k + 1]); var c = SphereGrid.P(m, m.Triangles[k + 2]);
        return Geo((a.X + b.X + c.X, a.Y + b.Y + c.Y, a.Z + b.Z + c.Z), west);
    }

    private static double Area(SphereMesh m, int k)
    {
        var a = SphereGrid.P(m, m.Triangles[k]); var b = SphereGrid.P(m, m.Triangles[k + 1]); var c = SphereGrid.P(m, m.Triangles[k + 2]);
        double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
        double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
        return Math.Sqrt(cx * cx + cy * cy + cz * cz) / 2;
    }

    // The darkened triangles cover exactly the world outside the theatre (their area that of the sphere less the box's, to 0.1%: no hole,
    // no overlap, no seam at the date line), each outside the box; the shadow's inside it; the fallback hairline's on its edge.
    public static void TheFrameCoversTheWorldOutsideTheTheatre()
    {
        foreach (var t in Theatres)
        {
            SphereMesh m = SphereGrid.Frame(t.S, t.N, t.W, t.E, 2.3, 1, 0.06);
            double beyond = 0;
            int shadows = 0, hairlines = 0;
            for (int k = 0; k < m.Triangles.Count; k += 3)
            {
                byte kind = m.Kinds[m.Triangles[k]];
                var (lat, lon) = Centroid(m, k, t.W);
                bool inside = lat > t.S + 1e-6 && lat < t.N - 1e-6 && lon > t.W + 1e-6 && lon < t.E - 1e-6;
                if (kind == SphereGrid.Beyond)
                {
                    beyond += Area(m, k);
                    Assert.True(!inside, $"{t.Name}: a darkened triangle inside the theatre at {lat:0.00}/{lon:0.00}");
                }
                else if (kind == SphereGrid.Hairline)
                {
                    hairlines++;
                    Assert.True(inside, $"{t.Name}: a hairline triangle outside at {lat:0.00}/{lon:0.00}");
                    double fromEdge = Math.Min(Math.Min(lat - t.S, t.N - lat), Math.Min(lon - t.W, t.E - lon));
                    Assert.True(fromEdge < 0.06, $"{t.Name}: a hairline triangle {fromEdge:0.000} degrees from the edge");
                }
                else
                {
                    shadows++;
                    Assert.True(inside, $"{t.Name}: a shadow triangle outside at {lat:0.00}/{lon:0.00}");
                }
            }
            double want = 4 * Math.PI - (Math.Sin(t.N * Math.PI / 180) - Math.Sin(t.S * Math.PI / 180)) * (t.E - t.W) * Math.PI / 180;
            Assert.InRange(beyond / want, 0.999, 1.001, $"{t.Name}: the darkened area against the sphere less the theatre");
            Assert.True(shadows > 0 && hairlines > 0, $"{t.Name}: {shadows} shadow and {hairlines} hairline triangles");
            // (No hairline ribbon unless asked: the game's line renderer strokes it.)
            SphereMesh plain = SphereGrid.Frame(t.S, t.N, t.W, t.E, 2.3, 1);
            Assert.True(plain.Kinds.All(k => k != SphereGrid.Hairline), $"{t.Name}: no hairline in the frame by default");
        }
    }

    // The hairline's ring for the game's renderer: every point on the edge, each once, from the NW corner, a degree apart at most (a parallel
    // followed closely by great circles), clockwise on the map (north edge eastward first).
    public static void TheHairlineIsOneClosedRingOnTheEdge()
    {
        foreach (var t in Theatres)
        {
            List<(double Lat, double Lon)> ring = SphereGrid.EdgeRing(t.S, t.N, t.W, t.E, 1);
            Assert.True(ring[0] == (t.N, t.W) && ring[1].Lat == t.N && ring[1].Lon > t.W, $"{t.Name}: starts at the NW corner, eastward");
            foreach (var (lat, lon) in ring)
                Assert.True(Math.Abs(lat - t.S) < 1e-9 || Math.Abs(lat - t.N) < 1e-9 || Math.Abs(lon - t.W) < 1e-9 || Math.Abs(lon - t.E) < 1e-9,
                            $"{t.Name}: {lat}/{lon} off the edge");
            Assert.True(ring.Distinct().Count() == ring.Count, $"{t.Name}: a point twice");
            for (int k = 0; k < ring.Count; k++)
            {
                var a = ring[k]; var b = ring[(k + 1) % ring.Count];
                double step = Math.Max(Math.Abs(a.Lat - b.Lat), Math.Abs(a.Lon - b.Lon));
                Assert.True(step > 0 && step <= 1 + 1e-9 && (a.Lat == b.Lat || a.Lon == b.Lon), $"{t.Name}: {a} to {b}");
            }
            int lons = SphereGrid.Steps(t.W, t.E, 1).Length, lats = SphereGrid.Steps(t.S, t.N, 1).Length;
            Assert.True(ring.Count == 2 * (lons - 1) + 2 * (lats - 1), $"{t.Name}: {ring.Count} points");
        }
    }

    // A box that is not a theatre is refused, not drawn wrong.
    public static void ABackwardBoxIsRefused()
    {
        foreach (Action make in new Action[]
        {
            () => SphereGrid.Frame(-47, 62, 90, -150, 2.3, 1), () => SphereGrid.Frame(62, -47, 90, 210, 2.3, 1),
            () => SphereGrid.Patch(10, 10, 0, 5, 10, 10, 0, 5, 1), () => SphereGrid.EdgeRing(0, 10, 0, 400, 1),
        })
        {
            bool refused = false;
            try
            {
                make();
            }
            catch (ArgumentException)
            {
                refused = true;
            }
            Assert.True(refused, "a backward or empty box refused");
        }
    }

    // A guard against a step change: each shipped theatre's frame stays well under 100,000 vertices (made once when the map opens).
    public static void TheFramesStaySmall()
    {
        foreach (var t in Theatres)
        {
            int plain = SphereGrid.Frame(t.S, t.N, t.W, t.E, 2.3, 1).VertexCount, n = SphereGrid.Frame(t.S, t.N, t.W, t.E, 2.3, 1, 0.06).VertexCount;
            Console.WriteLine($"    {t.Name}: frame {plain} vertices ({n} with the fallback hairline ribbon)");
            Assert.True(n < 100_000, $"{t.Name}: {n} vertices");
        }
    }
}
