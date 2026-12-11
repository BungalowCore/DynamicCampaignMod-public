using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;

// (1.0.1 sat-globe, item 9) Intelligence › SATELLITES' pass tracks on a small globe centred on the theatre: the projection and
// its scale per theatre, a pass's whole orbit rim to rim (display only), and the texture's one-time paint, timed with the game's own lowres.raw.
internal static class SatelliteGlobeTests
{
    private static GeoBounds Bounds(string id) => CampaignDefinition.Load(TestPaths.Campaign(id)).bounds;

    // The projection: the theatre's middle at the disc's centre, a point and back, the far side told; the scale: Hold the Gap and Red Tide the
    // whole disc (R 176), a smaller theatre more, the Black Sea tutorial zoomed in past the panel, each theatre inside the panel.
    public static void EachTheatreItsOwnScale()
    {
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "pacific_1985_red_tide", "east_asia_1985", "black_sea_1985_tutorial" })
        {
            GeoBounds b = Bounds(id);
            OrthoGlobe g = OrthoGlobe.For(b);
            var (cx, cy, front) = g.Project((b.latMin + b.latMax) / 2, (b.lonMin + b.lonMax) / 2);
            Assert.True(front && Math.Abs(cx - g.Cx) < 1e-6 && Math.Abs(cy - g.Cy) < 1e-6, $"{id}: centred");
            Assert.True(g.R >= 176, $"{id}: at least the whole disc ({g.R:0})");
            foreach (GeoPoint p in g.Ring())
            {
                var (x, y, f) = g.Project(p.Lat, p.Lon);
                Assert.True(f && x >= 0 && x <= OrthoGlobe.Width && y >= 0 && y <= OrthoGlobe.Height, $"{id}: its edge in the panel ({p.Lat:0.#}, {p.Lon:0.#} at {x:0}, {y:0})");
                Assert.True(g.Inverse(x, y, out double lat, out double lon) && Math.Abs(lat - p.Lat) < 1e-6 && Math.Abs(GeoPoint.Lon180(lon - p.Lon)) < 1e-6, $"{id}: and back");
            }
            Assert.True(!g.Project(-((b.latMin + b.latMax) / 2), (b.lonMin + b.lonMax) / 2 + 180).Front, $"{id}: the antipode behind");
            if (id == "black_sea_1985_tutorial")
                Assert.True(2 * g.R > OrthoGlobe.Height * 3, $"the Black Sea zoomed in ({g.R:0})");
            if (id == "atlantic_1972_hold_the_gap")
                Assert.True(Math.Abs(g.R - 176) < 1e-6, $"Hold the Gap: the whole disc ({g.R:0})");
        }
    }

    // A pass's whole orbit: ±31 minutes a sample every 30 s (125 points), through the pass's own middle, longitudes on without a jump, the edges
    // half the swath out; drawn rim to rim (split where it goes behind), strong part inside the theatre.
    public static void APassRimToRim()
    {
        CampaignSim sim = TestWorld.NewSim();
        GeoBounds b = sim.State.Definition.bounds;
        var passes = new List<SatellitePass>();
        foreach (Satellite sat in SatelliteOrbits.SetOf(sim.State, sim.State.Definition.Side("blue")))
            SatelliteOrbits.PassesInto(sat, b, sim.State.Now.Date, sim.State.Now.Date.AddDays(1), passes, true);
        Assert.True(passes.Count > 0, "(a pass in the day)");
        OrthoGlobe g = OrthoGlobe.For(b);
        var track = new List<GeoPoint>();
        var left = new List<GeoPoint>();
        var right = new List<GeoPoint>();
        foreach (SatellitePass p in passes)
        {
            SatelliteOrbits.WholeOrbit(p, SatelliteOrbits.GlobeHalfMinutes, track, left, right);
            Assert.True(track.Count == 125 && left.Count == 125 && right.Count == 125, $"{p.Name}: {track.Count} points");
            GeoPoint mid = track[62];
            Assert.True(Math.Abs(mid.Lat - p.Label.Lat) < 0.01 && Math.Abs(GeoPoint.Lon180(mid.Lon - p.Label.Lon)) < 0.01, $"{p.Name}: through its middle ({mid.Lat:0.##}, {mid.Lon:0.##} / {p.Label.Lat:0.##}, {p.Label.Lon:0.##})");
            for (int i = 1; i < track.Count; i++)
                Assert.True(Math.Abs(track[i].Lon - track[i - 1].Lon) < 30, $"{p.Name}: no jump at {i}");
            double edge = GeoPoint.DistanceNm(track[62], left[62]);
            Assert.True(Math.Abs(edge - p.Satellite.HalfSwathNm) < 1, $"{p.Name}: the edge {edge:0} nm out");
            Assert.True(g.Polyline(track) != null && g.Polygon(left, right) != null, $"{p.Name}: drawn");
            // (Its stretch over the theatre is a part of the whole: it starts before and ends after.)
            Assert.True(track.Count(q => g.InTheatre(q.Lat, q.Lon)) < track.Count, $"{p.Name}: beyond the theatre too");
        }
    }

    // The texture, painted once a theatre: the world's coarse mask read once (0.4°), then every pixel inverse-projected; land and sea where they
    // should be, the world outside the theatre darkened, the graticule and the hairline drawn. The cost measured here (.NET; the game's Mono
    // slower) and said in the game's log each time it paints (IntelGlobe).
    public static void TheGlobePaintsOnceCheaply()
    {
        var timer = Stopwatch.StartNew();
        WorldMask world = Heightmap.World(TestPaths.Heightmap);
        long read = timer.ElapsedMilliseconds;
        Assert.True(world.Land(48.85, 2.35) && !world.Land(45, -30) && world.Land(-25, 135) && !world.Land(0, -150), "Paris land, the Atlantic and Pacific sea, Australia land");
        foreach (string id in new[] { "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial" })
        {
            GeoBounds b = Bounds(id);
            OrthoGlobe g = OrthoGlobe.For(b);
            Heightmap heights = Heightmap.Load(b, TestPaths.Heightmap);
            int s = OrthoGlobe.TextureScale(g.R), w = 720 * s, h = 380 * s;
            timer.Restart();
            byte[] kinds = g.Paint(w, h, s, (lat, lon) => g.InTheatre(lat, lon) ? heights.At(lat, lon) >= 0 : world.Land(lat, lon));
            long paint = timer.ElapsedMilliseconds;
            Console.WriteLine($"    {id}: world mask {read} ms, painted {w} x {h} in {paint} ms (R {g.R:0})");
            int Count(Func<byte, bool> f) => kinds.Count(f);
            Assert.True(Count(k => (k & 0x0F) == OrthoGlobe.Sea) > 1000 && Count(k => (k & 0x0F) == OrthoGlobe.Land) > 1000 && Count(k => (k & 0x0F) == OrthoGlobe.Coast) > 100, $"{id}: land, sea, coast");
            Assert.True(Count(k => (k & OrthoGlobe.Grid) != 0) > 500 && Count(k => (k & OrthoGlobe.Edge) != 0) > 500, $"{id}: the graticule and the hairline");
            byte centre = kinds[(int)(g.Cy * s) * w + (int)(g.Cx * s)];
            Assert.True((centre & OrthoGlobe.Outside) == 0, $"{id}: the middle not darkened");
            if (id == "atlantic_1972_hold_the_gap")
            {
                Assert.True(Count(k => (k & OrthoGlobe.Outside) != 0) > 10000 && kinds[0] == OrthoGlobe.Background, "the world beyond darkened, the panel's corner bare");
                Assert.True(Count(k => k == OrthoGlobe.Halo) > 1000 && Count(k => (k & OrthoGlobe.Rim) != 0) > 1000, "the halo and the rim");
            }
            Assert.True(paint < 1500, $"{id}: painted in {paint} ms");
        }
    }
}
