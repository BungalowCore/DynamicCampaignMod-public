using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

// (Campaign limit edge, look F) The figures round the theatre (Core/Geo/TheatreEdge). ((The latitude and longitude marks
// were missing from the map limits) Back for the globe; the flat sheet's turn tests stayed behind with it.)
internal static class TheatreEdgeTests
{
    private static class Assert2
    {
        public static void Equal<T>(T want, T got, string what) => Assert.True(Equals(want, got), $"{what}: {got}, not {want}");
    }

    // (Look F) Small figures at a fixed size: every 10° while two never touch, every 30° from further out, never touching either.
    public static void FiguresNeverTouch()
    {
        // ("170°W", the widest, at a generous 0.65 em a character, and a figure's width of room between two.)
        double widest = 5 * 0.65 * TheatreEdge.FigureSize;
        Assert.True(TheatreEdge.FigureSize <= 11, "small figures, as look F's");
        Assert2.Equal(10.0, TheatreEdge.FiguresEvery(16), "every 10° at a close zoom");
        Assert2.Equal(30.0, TheatreEdge.FiguresEvery(3), "every 30° far out");
        Assert.True(TheatreEdge.DenseEvery * TheatreEdge.SparseBelowPpd >= 1.5 * widest, "the 10° set apart where it is shown");
        Assert.True(TheatreEdge.SparseEvery * 2 >= 1.5 * widest, "the 30° set apart down to 2 px a degree");
    }

    // Figures on multiples of the frame's step inside the limits, none on the limits themselves.
    public static void FiguresStayInsideTheLimits()
    {
        Assert.True(TheatreEdge.Labels(-47, 62, 10).SequenceEqual(new double[] { -40, -30, -20, -10, 0, 10, 20, 30, 40, 50, 60 }), "Pacific latitudes");
        Assert.True(TheatreEdge.Labels(90, 210, 10).First() == 100 && TheatreEdge.Labels(90, 210, 10).Last() == 200, "no figure on a limit");
        Assert.True(TheatreEdge.Labels(90, 210, 30).SequenceEqual(new double[] { 120, 150, 180 }), "the coarse set");
        Assert.True(TheatreEdge.Labels(-80, 45, 10).First() == -70, "the Atlantic, west of Greenwich");
    }

    // Read as on a chart: past the date line, degrees west.
    public static void FiguresReadAsOnAChart()
    {
        Assert2.Equal("10°S", TheatreEdge.LatName(-10), "south");
        Assert2.Equal("0°", TheatreEdge.LatName(0), "the equator");
        Assert2.Equal("60°N", TheatreEdge.LatName(60), "north");
        Assert2.Equal("100°E", TheatreEdge.LonName(100), "east");
        Assert2.Equal("180°", TheatreEdge.LonName(180), "the date line");
        Assert2.Equal("170°W", TheatreEdge.LonName(190), "a continuous longitude past it");
        Assert2.Equal("150°W", TheatreEdge.LonName(210), "the Pacific's east limit");
        Assert2.Equal("70°W", TheatreEdge.LonName(-70), "the Atlantic");
        Assert2.Equal("0°", TheatreEdge.LonName(0), "Greenwich");
    }

    // (The globe's figures round a Pacific box (-47..62, 90..210): the latitudes on the west and east edges, the longitudes on
    // the north and south edges, "180°" once an edge, the far-out set a part of the near one.)
    public static void FiguresGoRoundTheEdge()
    {
        var figures = TheatreEdge.Figures(-47, 62, 90, 210);
        Assert2.Equal(2 * 11 + 2 * 11, figures.Count, "11 latitudes on two edges, 11 longitudes on two");
        Assert.True(figures.Where(f => f.Side == TheatreEdge.Side.West).All(f => f.Lon == 90) && figures.Where(f => f.Side == TheatreEdge.Side.East).All(f => f.Lon == 210),
                    "the latitudes on the west and east limits");
        Assert.True(figures.Where(f => f.Side == TheatreEdge.Side.North).All(f => f.Lat == 62) && figures.Where(f => f.Side == TheatreEdge.Side.South).All(f => f.Lat == -47),
                    "the longitudes on the north and south limits");
        Assert2.Equal(1, figures.Count(f => f.Side == TheatreEdge.Side.North && f.Text == "180°"), "180 once on the north edge");
        Assert.True(!figures.Any(f => f.Text == "180°E" || f.Text == "180°W"), "never 180°E or 180°W");
        Assert2.Equal("170°W", figures.First(f => f.Side == TheatreEdge.Side.South && f.Lon == 190).Text, "past the date line, west");
        Assert.True(figures.Where(f => f.Sparse).Select(f => f.Side == TheatreEdge.Side.North || f.Side == TheatreEdge.Side.South ? f.Lon : f.Lat)
                        .All(v => Math.Abs(v % 30) < 1e-9), "the far-out set on multiples of 30");
        Assert2.Equal(3, figures.Count(f => f.Sparse && f.Side == TheatreEdge.Side.North), "120, 150 and 180 far out");
        // (The Black Sea tutorial's bounds, 38..48 / 24..46: one latitude a side, 30°E and 40°E along the north and south edges.)
        var blackSea = TheatreEdge.Figures(38, 48, 24, 46);
        Assert.True(blackSea.Count(f => f.Side == TheatreEdge.Side.West) == 1 && blackSea.Count(f => f.Side == TheatreEdge.Side.North) == 2, "the Black Sea's few figures");
        Assert2.Equal(0, TheatreEdge.Figures(41, 47, 27, 42).Count(f => f.Side == TheatreEdge.Side.West), "a box with no 10° latitude inside: none");
    }

    // (The Atlantic campaigns' 78°N edge at the whole-globe zoom (9.4 px a degree at the centre): its longitudes are
    // a fifth as far apart on the screen as at the equator, so they take the 30° set by their own edge's scale while the latitudes keep 10°;
    // neighbouring figures along each edge never touch.)
    public static void FarNorthFiguresNeverTouch()
    {
        const double ppd = 9.4;
        var figures = TheatreEdge.Figures(-10, 78, -80, 45);
        foreach (TheatreEdge.Side side in new[] { TheatreEdge.Side.North, TheatreEdge.Side.South, TheatreEdge.Side.West })
        {
            var shown = figures.Where(f => f.Side == side && TheatreEdge.Wanted(f, ppd))
                .OrderBy(f => side == TheatreEdge.Side.West ? f.Lat : f.Lon).ToList();
            Assert.True(shown.Count >= 2, $"{side}: figures shown");
            for (int i = 1; i < shown.Count; i++)
            {
                TheatreEdge.Figure a = shown[i - 1], b = shown[i];
                // (Along a parallel, the longitudes' spacing times the cosine; along a meridian the latitudes' height is what must not touch.)
                double apart = side == TheatreEdge.Side.West ? (b.Lat - a.Lat) * ppd : (b.Lon - a.Lon) * TheatreEdge.PpdAlong(a, ppd);
                double room = side == TheatreEdge.Side.West ? TheatreEdge.FigureSize * 1.4 : (TheatreEdge.WidthPx(a.Text) + TheatreEdge.WidthPx(b.Text)) / 2;
                Assert.True(apart >= room, $"{side}: {a.Text} and {b.Text} {apart:0.0} px apart, {room:0.0} needed");
            }
        }
        Assert.True(figures.Where(f => f.Side == TheatreEdge.Side.North).All(f => TheatreEdge.Wanted(f, ppd) == f.Sparse), "78°N: only the 30° set");
        Assert.True(figures.Where(f => f.Side == TheatreEdge.Side.West).All(f => TheatreEdge.Wanted(f, ppd)), "the latitudes keep every 10°");
    }
}
