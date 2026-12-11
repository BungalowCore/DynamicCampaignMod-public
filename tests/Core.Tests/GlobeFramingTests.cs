using System;
using DynamicCampaignMod.Core.Geo;

// ((Globe map, step 1: a total conversion, no more old map) Where the campaign globe opens: the theatre centred and
// fitted on the orthographic disc (Core/Geo/GlobeFraming).
internal static class GlobeFramingTests
{
    // A theatre's farthest edge point in view pixels from the view's middle at the framed zoom, across and up.
    private static (double X, double Y) Extent(double latMin, double latMax, double lonMin, double lonMax, float zoom)
    {
        double scale = GlobeFraming.ScaleOfZoom(zoom) * GlobeFraming.EarthRadiusM, cLat = (latMin + latMax) / 2, cLon = (lonMin + lonMax) / 2;
        double x = 0, y = 0;
        for (int i = 0; i <= 100; i++)
        {
            double t = i / 100.0;
            foreach (var (lat, lon) in new[] { (latMin, lonMin + t * (lonMax - lonMin)), (latMax, lonMin + t * (lonMax - lonMin)), (latMin + t * (latMax - latMin), lonMin), (latMin + t * (latMax - latMin), lonMax) })
            {
                var p = GlobeFraming.Project(lat, lon, cLat, cLon);
                x = Math.Max(x, Math.Abs(p.X) * scale);
                y = Math.Max(y, Math.Abs(p.Y) * scale);
            }
        }
        return (x, y);
    }

    // The zoom figures are the game's (ViewTransform): a zoom and its scale agree both ways, and the whole globe in a 1080-pixel view is
    // about zoom 3.73 (the game's floor for the flat map's opening zoom 4: the globe a little larger than the view).
    public static void ZoomFiguresAreTheGames()
    {
        Assert.InRange(GlobeFraming.ZoomOfScale(GlobeFraming.ScaleOfZoom(5.5f)), 5.499, 5.501, "zoom to scale and back");
        Assert.InRange(GlobeFraming.WholeGlobeZoom(1920, 1080), 3.72, 3.74, "the whole globe in 1080 pixels");
        Assert.True(GlobeFraming.WholeGlobeZoom(1080, 1920) == GlobeFraming.WholeGlobeZoom(1920, 1080), "the shorter side counts");
    }

    // A small theatre (the Black Sea's) centred on its middle, zoomed in well past the whole globe, and fitting the view with its margin
    // while filling it on one side.
    public static void SmallTheatreFitsTheView()
    {
        var (lat, lon, zoom) = GlobeFraming.Frame(40, 47.5, 26, 42.5, 1920, 1080);
        Assert.InRange(lat, 43.74, 43.76, "centred on the theatre's latitude");
        Assert.InRange(lon, 34.24, 34.26, "and longitude");
        Assert.True(zoom > GlobeFraming.WholeGlobeZoom(1920, 1080) + 1.5, $"zoomed in on the theatre ({zoom:0.00})");
        var (x, y) = Extent(40, 47.5, 26, 42.5, zoom);
        Assert.True(x <= 960 * GlobeFraming.Margin + 1 && y <= 540 * GlobeFraming.Margin + 1, $"inside the view ({x:0} x {y:0} px from the middle)");
        Assert.True(x >= 960 * GlobeFraming.Margin - 5 || y >= 540 * GlobeFraming.Margin - 5, $"filling it on one side ({x:0} x {y:0} px)");
    }

    // The Pacific's theatre (100E to 150W, 50S to 62N) nearly fills the disc: centred on its middle, a little closer than the whole globe,
    // and inside the view.
    public static void PacificNearlyTheWholeGlobe()
    {
        var (lat, lon, zoom) = GlobeFraming.Frame(-50, 62, 100, 210, 1920, 1080);
        Assert.InRange(lat, 5.99, 6.01, "the theatre's middle latitude");
        Assert.InRange(lon, 154.99, 155.01, "its middle longitude");
        float whole = GlobeFraming.WholeGlobeZoom(1920, 1080);
        Assert.True(zoom >= whole && zoom < whole + 0.3, $"about the whole globe ({zoom:0.00}, the whole globe {whole:0.00})");
        var (x, y) = Extent(-50, 62, 100, 210, zoom);
        Assert.True(x <= 960 * GlobeFraming.Margin + 1 && y <= 540 * GlobeFraming.Margin + 1, $"inside the view ({x:0} x {y:0} px from the middle)");
    }

    // A theatre reaching past the horizon from its middle (200 degrees of longitude) gets the whole disc.
    public static void PastTheHorizonGetsTheWholeGlobe()
    {
        float zoom = GlobeFraming.Frame(-30, 30, 60, 260, 1920, 1080).Zoom;
        Assert.True(Math.Abs(zoom - GlobeFraming.WholeGlobeZoom(1920, 1080)) < 1e-4, $"the whole globe ({zoom:0.00})");
    }

    // A theatre across the date line in the campaign's continuous longitudes (150E to 130W): its centre given as the game counts it, -170.
    public static void DateLineCentreIsNormalised()
    {
        var (_, lon, zoom) = GlobeFraming.Frame(10, 40, 150, 230, 1920, 1080);
        Assert.InRange(lon, -170.01, -169.99, "190 read as 170W");
        var (x, y) = Extent(10, 40, 150, 230, zoom);
        Assert.True(x <= 960 * GlobeFraming.Margin + 1 && y <= 540 * GlobeFraming.Margin + 1, $"the theatre inside the view across the date line ({x:0} x {y:0} px)");
    }

    // (The globe opens where the flat map did: at the authored view of every shipped campaign (no framing); framed
    // only for a campaign with no "view"; never back from a battle.)
    public static void OpensAtTheAuthoredView()
    {
        Assert.True(!GlobeFraming.FramesTheatre(backFromBattle: false, viewAuthored: true), "an authored view: opened there");
        Assert.True(GlobeFraming.FramesTheatre(backFromBattle: false, viewAuthored: false), "no view: the theatre framed");
        Assert.True(!GlobeFraming.FramesTheatre(backFromBattle: true, viewAuthored: false), "back from a battle: the battle area");
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
            Assert.True(DynamicCampaignMod.Core.Data.CampaignDefinition.Load(TestPaths.Campaign(id)).ViewAuthored, $"{id} gives its own opening view");
    }

    // A larger theatre opens further out than a smaller one inside it; never past MaxZoom, however small; a view not measured yet gets the
    // flat map's opening zoom.
    public static void ZoomFollowsTheTheatresSize()
    {
        float atlantic = GlobeFraming.Frame(20, 75, -80, 45, 1920, 1080).Zoom;
        float northSea = GlobeFraming.Frame(50, 62, -5, 10, 1920, 1080).Zoom;
        Assert.True(northSea > atlantic, $"the North Sea ({northSea:0.00}) closer than the Atlantic ({atlantic:0.00})");
        Assert.True(GlobeFraming.Frame(40, 40, 30, 30, 1920, 1080).Zoom <= GlobeFraming.MaxZoom, "a point theatre stops at MaxZoom");
        Assert.True(GlobeFraming.Frame(40, 47.5, 26, 42.5, 0, 0).Zoom == GlobeFraming.FallbackZoom, "no view size yet: the flat map's zoom 4");
    }

    // ((Globe map, package 4) The orthographic plane about a centre worked out once (the wind, the names): a place to the plane and
    // back, longitudes past 180 and across the date line included, in the centre's turn.)
    public static void OrthoRoundTrip()
    {
        var c = new GlobeFraming.Centre(35, 140);
        foreach (var (lat, lon) in new[] { (40.0, 150.0), (20.0, 120.0), (50.0, 200.0), (-10.0, 175.0), (35.0, 140.0), (80.0, 100.0) })
        {
            Assert.True(GlobeFraming.Project(c, lat, lon, out double x, out double y), $"{lat}/{lon} on the near side");
            Assert.True(GlobeFraming.Unproject(c, x, y, out double backLat, out double backLon), $"{lat}/{lon} back on the disc");
            Assert.True(Math.Abs(backLat - lat) < 1e-9 && Math.Abs(backLon - lon) < 1e-9, $"{lat}/{lon} back as {backLat}/{backLon}");
        }
    }

    // Behind the horizon (more than 90 degrees from the centre, the game's z < 0): false; just in front of it: true.
    public static void OrthoBehindTheLimb()
    {
        var c = new GlobeFraming.Centre(0, 140);
        Assert.True(!GlobeFraming.Project(c, 0, 140 + 100, out _, out _), "100 degrees east: behind");
        Assert.True(!GlobeFraming.Project(c, -35, -40, out _, out _), "the antipode's side: behind");
        Assert.True(GlobeFraming.Project(c, 0, 140 + 80, out double x, out _) && x > 0.98, "80 degrees east: near the limb, in front");
        Assert.True(!GlobeFraming.Project(new GlobeFraming.Centre(60, 0), -40, 0, out _, out _), "100 degrees south of a northern centre: behind");
    }

    // The inverse fails off the disc (NaN out), and holds on its edge.
    public static void OrthoInverseFailsOffTheDisc()
    {
        var c = new GlobeFraming.Centre(35, 140);
        Assert.True(!GlobeFraming.Unproject(c, 0.8, 0.7, out double lat, out double lon) && double.IsNaN(lat) && double.IsNaN(lon), "off the disc: false, NaN");
        Assert.True(GlobeFraming.Unproject(c, 1, 0, out lat, out lon) && Math.Abs(GlobeFraming.Distance(35, 140, lat, lon) - Math.PI / 2) < 1e-9, "on its edge: 90 degrees away");
    }

    // The game's formulas (MapGeoMath.GeoToViewFrame) at known points: the centre at the middle, 90 degrees east on the equator at x = 1, the
    // north pole from an equatorial centre at y = 1; and the precomputed form the same as the tuple form everywhere.
    public static void OrthoMatchesTheGame()
    {
        var c = new GlobeFraming.Centre(0, 30);
        GlobeFraming.Project(c, 0, 30, out double x, out double y);
        Assert.True(Math.Abs(x) < 1e-12 && Math.Abs(y) < 1e-12, "the centre at (0, 0)");
        GlobeFraming.Project(c, 0, 120, out x, out y);
        Assert.True(Math.Abs(x - 1) < 1e-12 && Math.Abs(y) < 1e-12, $"90 degrees east at (1, 0): ({x}, {y})");
        GlobeFraming.Project(c, 90, 77, out x, out y);
        Assert.True(Math.Abs(x) < 1e-12 && Math.Abs(y - 1) < 1e-12, $"the pole at (0, 1): ({x}, {y})");
        var random = new Random(1985);
        for (int i = 0; i < 200; i++)
        {
            double cLat = random.NextDouble() * 160 - 80, cLon = random.NextDouble() * 360, lat = random.NextDouble() * 180 - 90, lon = random.NextDouble() * 720 - 180;
            var tuple = GlobeFraming.Project(lat, lon, cLat, cLon);
            bool near = GlobeFraming.Project(new GlobeFraming.Centre(cLat, cLon), lat, lon, out x, out y);
            Assert.True(near == tuple.Near && Math.Abs(x - tuple.X) < 1e-12 && Math.Abs(y - tuple.Y) < 1e-12, $"the same projection at {lat}/{lon} about {cLat}/{cLon}");
        }
    }

    // ((Package 4) The names' cull on a pan (GlobeFraming.OutOfView): a 1920 × 1080 view, 400 px for the Earth's
    // radius, about 30N 135E. In view at the centre; out of view past the horizon by more than the radius; in view just behind the horizon
    // within its radius; out of view on the disc but off the view's side by more than its radius in pixels; in view when its radius reaches in.
    public static void OrthoNamesOutOfViewOnAPan()
    {
        var c = new GlobeFraming.Centre(30, 135);
        double s = 400 / GlobeFraming.EarthRadiusM, deg = Math.PI / 180;
        bool Out(double lat, double lon, double radius) => GlobeFraming.OutOfView(c, lat, lon, radius, s, 0, 0, -s, 960, 540, 1920, 1080);
        Assert.True(!Out(30, 135, 2 * deg), "the centre: in view");
        Assert.True(Out(-30, 315, 5 * deg), "the antipode: out");
        Assert.True(Out(0, 135 + 100, 5 * deg), "about 99 degrees away, 5 of radius: out (behind the horizon)");
        Assert.True(!Out(0, 135 + 100, 30 * deg), "the same, 30 of radius: reaching over the horizon, in");
        Assert.True(!Out(0, 135 + 92, 5 * deg), "just behind the horizon within its radius: in");
        // (Within a 400-px disc in a 1920-px view every near-side point is inside the view: a small view instead.)
        bool OutSmall(double lat, double lon, double radius) => GlobeFraming.OutOfView(c, lat, lon, radius, s, 0, 0, -s, 100, 100, 200, 200);
        Assert.True(OutSmall(30, 135 + 40, 2 * deg), "on the disc, far off a small view's right: out");
        Assert.True(!OutSmall(30, 135 + 40, 30 * deg), "the same with a radius reaching into the view: in");
    }
}
