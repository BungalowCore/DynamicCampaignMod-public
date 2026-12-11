using System;
using System.IO;
using DynamicCampaignMod.Core.Geo;

// ((The range ring could show no circle.) The range ring on the campaign globe. Its points (Core/Geo/RangeRing) are
// tested here; that the drawing layer is handed to the globe's line renderer, taken off it with the globe, and the ring's points written over
// the game's needs the game, so it is pinned by reading the source.
internal static class RangeRingTests
{
    private static string Source(params string[] path)
    {
        string src = Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src");
        return File.ReadAllText(Path.Combine(src, Path.Combine(path)));
    }

    private static string Body(string text, string from, string to)
    {
        int start = text.IndexOf(from, StringComparison.Ordinal);
        Assert.True(start >= 0, $"(not found: {from})");
        int end = text.IndexOf(to, start + from.Length, StringComparison.Ordinal);
        Assert.True(end > start, $"(not found after it: {to})");
        return text.Substring(start, end - start);
    }

    // 128 points, each at the radius from the centre (the great-circle distance centre to edge), the first the edge itself, going round once;
    // in the open sea, at 60 degrees north, across the date line (the campaign's longitudes run on past 180), and a ring 1,500 nm wide.
    public static void EveryPointIsAtTheRadiusAndTheFirstIsTheEdge()
    {
        var cases = new (string What, GeoPoint Centre, GeoPoint Edge)[]
        {
            ("the Philippine Sea", new GeoPoint(20, 130), new GeoPoint(22.5, 133)),
            ("60 north", new GeoPoint(60, -20), new GeoPoint(61, -14)),
            ("across the date line", new GeoPoint(30, 178), new GeoPoint(28, 185)),
            ("from past the line", new GeoPoint(21.3, 202.1), new GeoPoint(25, 196)),
            ("a wide ring", new GeoPoint(35, 140), new GeoPoint(52, 165)),
            ("due north", new GeoPoint(10, 100), new GeoPoint(12, 100)),
        };
        foreach (var (what, centre, edge) in cases)
        {
            double nm = RangeRing.RadiusNm(centre, edge), bearing = GeoPoint.BearingDeg(centre, edge);
            Assert.True(Math.Abs(nm - GeoPoint.DistanceNm(centre, edge)) < 1e-9 && nm > 100, $"{what}: the radius {nm:0.0} nm");
            GeoPoint first = RangeRing.Vertex(centre, nm, bearing, 0);
            Assert.True(GeoPoint.DistanceNm(first, edge) < 0.01, $"{what}: the first point is the point clicked ({GeoPoint.DistanceNm(first, edge):0.0000} nm off)");
            double turned = 0, last = bearing;
            for (int i = 0; i < RangeRing.Vertices; i++)
            {
                GeoPoint at = RangeRing.Vertex(centre, nm, bearing, i);
                Assert.True(Math.Abs(GeoPoint.DistanceNm(centre, at) - nm) < 0.01, $"{what}: point {i} at {GeoPoint.DistanceNm(centre, at):0.000} nm, the radius {nm:0.000}");
                Assert.True(at.Lon >= -180 && at.Lon <= 180 && at.Lat >= -90 && at.Lat <= 90, $"{what}: point {i} in the game's longitudes ({at})");
                double b = GeoPoint.BearingDeg(centre, at), step = ((b - last) % 360 + 540) % 360 - 180;
                Assert.True(i == 0 ? Math.Abs(step) < 1e-6 : Math.Abs(step - 360.0 / RangeRing.Vertices) < 1e-6, $"{what}: point {i} a step of {step:0.0000} degrees on");
                turned += step;
                last = b;
            }
            Assert.True(Math.Abs(turned - 360.0 * (RangeRing.Vertices - 1) / RangeRing.Vertices) < 1e-4, $"{what}: once round ({turned:0.00} degrees)");
        }
        Assert.True(RangeRing.Vertices == 128, "as many points as the game's own ring (ctx.Polygon(128))");
    }

    // The drawing layer handed to the globe's line renderer as the globe is made, and taken off it on both ways a globe goes down.
    public static void TheDrawingLayerIsHandedToTheGlobeAndTakenOffWithIt()
    {
        string tools = Source("UI", "Map", "DrawingTools.cs"), globe = Source("UI", "Map", "GlobeMap.cs");
        string register = Body(tools, "private static void Register()", "// On the campaign map, above the bases");
        Assert.True(register.Contains("_registeredLayer?.RemoveMap(_registered)") && register.Contains("_kept.AddMap(wanted)") && register.Contains("GlobeIdle.Wake("),
            "Register: off the last set, on the globe's, the idle globe woken");
        Assert.True(register.IndexOf("RemoveMap(", StringComparison.Ordinal) < register.IndexOf("AddMap(", StringComparison.Ordinal), "off the old before on the new");
        Assert.True(tools.Contains("internal static void OnGlobe(MapSourceSet sources)") && tools.Contains("internal static void OffGlobe() => OnGlobe(null);"), "OnGlobe and OffGlobe");
        // (The layer may come before the globe or after it; a campaign closed lets go of the globe's set too.)
        Assert.True(Body(tools, "public void Attach()", "_watch = ").Contains("Register();"), "Attach registers");
        Assert.True(Body(tools, "public static void Forget()", "private static MapSourceSet").Contains("Register();"), "Forget lets go");
        // (A collection cleared tells no item removed: the layer's own Clear takes the drawings off the renderer.)
        Assert.True(tools.Contains("_layer?.Clear();") && !tools.Contains("Graphics.Clear()"), "Clear drawings through the layer's own Clear");

        string make = Body(globe, "private static void Make(", "private static void Fail(");
        int instance = make.IndexOf("_instance = new MapInstance(", StringComparison.Ordinal), on = make.IndexOf("DrawingTools.OnGlobe(overlay?.Sources);", StringComparison.Ordinal);
        Assert.True(instance >= 0 && on > instance && make.Contains("parts.Add(overlay = new MapGeometryOverlay(palette, null, sources));"), "Make: the overlay's own sources, once the globe is made");
        string fail = Body(globe, "private static void Fail(", "private static void Check(");
        Assert.True(fail.Contains("DrawingTools.OffGlobe();") && fail.IndexOf("DrawingTools.OffGlobe();", StringComparison.Ordinal) < fail.IndexOf("instance?.Dispose();", StringComparison.Ordinal),
            "Fail: off before the globe is taken down");
        string detached = globe.Substring(globe.IndexOf("internal static void Detached()", StringComparison.Ordinal));
        Assert.True(detached.Contains("DrawingTools.OffGlobe();") && detached.IndexOf("DrawingTools.OffGlobe();", StringComparison.Ordinal) < detached.IndexOf("instance?.Dispose();", StringComparison.Ordinal),
            "Detached: off before the globe is taken down");
    }

    // The ring's points written over the game's: after every write of the game's (the ring being dragged too) and for the finished rings each
    // frame, only on the globe, only on a change, and left to the game when its list can't be reached.
    public static void TheRingsPointsAreTheCampaignsOnTheGlobe()
    {
        string readings = Source("UI", "Map", "DrawingReadings.cs"), patch = Source("Game", "Patches", "RingCirclePatch.cs"), tools = Source("UI", "Map", "DrawingTools.cs");
        Assert.True(patch.Contains("AccessTools.Method(typeof(RingDrawing), \"WriteGeometry\")") && patch.Contains("if (GlobeMap.On)") && patch.Contains("DrawingReadings.Circle(__instance);"),
            "the patch: after the game's write, on the globe only");
        string circle = Body(readings, "public static void Circle(RingDrawing ring)", "private static bool CircleReady()");
        Assert.True(circle.Contains("if (!GlobeMap.On || ring?.Center == null || ring.Extremis == null || !CircleReady())") && circle.Contains("RangeRing.Vertex(from, nm, bearing, i)")
                    && circle.Contains("RangeRing.RadiusNm(from, to)") && circle.Contains("ring.MarkDirty();") && circle.Contains("catch (Exception e)"), "Circle: the campaign's points, one render, never thrown");
        // (Nothing written, nothing made, while neither its centre nor its edge moved and the points are still ours.)
        int same = circle.IndexOf("return;", circle.IndexOf("bool same =", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.True(same > 0 && same < circle.IndexOf("vertices.Clear();", StringComparison.Ordinal) && !circle.Contains("new List<"), "only on a change, into the game's own list");
        string ring = Body(readings, "public static bool Ring(RingDrawing ring)", "public static void Circle(RingDrawing ring)");
        Assert.True(ring.Contains("if (globe && !CircleReady())\r\n                return false;") || ring.Contains("if (globe && !CircleReady())\n                return false;"),
            "without the game's list the ring is left to the game's own Update");
        Assert.True(ring.Contains("if (globe)\r\n                Circle(ring);") || ring.Contains("if (globe)\n                Circle(ring);"), "the finished rings from DrawingTools.Frame");
        Assert.True(tools.Contains("if (!(drawing is RingDrawing ring && DrawingReadings.Ring(ring)))"), "(Frame still asks DrawingReadings.Ring)");
        // (A ruler's label at the middle of the great circle the game draws on the globe.)
        Assert.True(readings.Contains("GeoPoint middle = GeoPoint.Midpoint(from, to);"), "the ruler's label on its line");
    }
}
