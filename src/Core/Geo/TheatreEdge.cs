using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Geo
{
    // (Kept small and faint) The theatre's edge round
    // campaign.json "bounds": the world beyond darkened, one faint hairline on the limit and small grey degree figures outside it.
    // ((Packages 3 to 5: the latitude and longitude marks at the map limits) Restored from the flat map's
    // (removed with it, 8ab1d9a9) for the globe (UI/Map/EdgeFigures): the figures' size and gap, which degrees get one at which zoom, how they
    // read; the flat sheet's turn maths stayed behind (the globe places by latitude and longitude). Look F: no ticks.
    public static class TheatreEdge
    {
        // The figures: their size and their gap from the line, in screen pixels; one every DenseEvery degrees, or SparseEvery under
        // SparseBelowPpd pixels a degree (closer, two figures would touch).
        public const double FigureSize = 11, FigureGapPx = 6;
        public const double DenseEvery = 10, SparseEvery = 30, SparseBelowPpd = 6;

        public static double FiguresEvery(double ppd) => ppd < SparseBelowPpd ? SparseEvery : DenseEvery;

        // (The pixels a degree along the figure's own edge: the longitudes along a parallel are closer by the cosine
        // of its latitude (the Atlantic's 78°N edge: a fifth), the latitudes along a meridian are not. `ppd` the settled scale at the centre.)
        public static double PpdAlong(Figure figure, double ppd) =>
            figure.Side == Side.North || figure.Side == Side.South ? ppd * Math.Cos(figure.Lat * Math.PI / 180) : ppd;

        // Whether a figure shows at that scale: each picks the 10° or the 30° set by its own edge's pixels a degree (PpdAlong).
        public static bool Wanted(Figure figure, double ppd) => FiguresEvery(PpdAlong(figure, ppd)) == DenseEvery || figure.Sparse;

        // A figure's width on screen, generous (0.65 em a character), as the flat edge's test reckoned it.
        public static double WidthPx(string text) => (text?.Length ?? 0) * 0.65 * FigureSize;

        // The multiples of `every` inside (min, max): the limits themselves take no figure, it would sit on the corner.
        public static IEnumerable<double> Labels(double min, double max, double every)
        {
            for (double v = Math.Floor(min / every + 1) * every; v < max; v += every)
                yield return v;
        }

        public static string LatName(double lat) =>
            lat == 0 ? "0°" : $"{Math.Abs(lat):0}°{(lat > 0 ? "N" : "S")}";

        // A continuous longitude as a chart reads it: 210 is 150°W; 180 once, "180°".
        public static string LonName(double lon)
        {
            double east = GeoPoint.Lon180(lon);
            return east == 0 || Math.Abs(east) == 180 ? $"{Math.Abs(east):0}°" : $"{Math.Abs(east):0}°{(east > 0 ? "E" : "W")}";
        }

        // Which side of the limit a figure stands on, outside it: the latitudes along the west and east edges, the longitudes along the north
        // and south edges.
        public enum Side { West, East, North, South }

        // (One figure: its point on the limit (continuous longitude, as the bounds are), its text, its side, and whether it is in
        // the far-out set too (a multiple of SparseEvery: the 30° set is part of the 10° one).)
        public readonly struct Figure
        {
            public readonly double Lat, Lon;
            public readonly string Text;
            public readonly Side Side;
            public readonly bool Sparse;

            public Figure(double lat, double lon, string text, Side side, bool sparse)
            {
                (Lat, Lon, Text, Side, Sparse) = (lat, lon, text, side, sparse);
            }
        }

        // Every figure round a theatre's limit (DenseEvery apart), made once: the latitudes on the west and east edges, the longitudes on the
        // north and south edges; across the date line in the Pacific (bounds 90..210: 180 read once as "180°", past it degrees west).
        public static List<Figure> Figures(double latMin, double latMax, double lonMin, double lonMax)
        {
            var figures = new List<Figure>();
            foreach (double lat in Labels(latMin, latMax, DenseEvery))
            {
                string name = LatName(lat);
                bool sparse = IsMultiple(lat, SparseEvery);
                figures.Add(new Figure(lat, lonMin, name, Side.West, sparse));
                figures.Add(new Figure(lat, lonMax, name, Side.East, sparse));
            }
            foreach (double lon in Labels(lonMin, lonMax, DenseEvery))
            {
                string name = LonName(lon);
                bool sparse = IsMultiple(lon, SparseEvery);
                figures.Add(new Figure(latMax, lon, name, Side.North, sparse));
                figures.Add(new Figure(latMin, lon, name, Side.South, sparse));
            }
            return figures;
        }

        private static bool IsMultiple(double v, double every) => Math.Abs(v / every - Math.Round(v / every)) < 1e-9;
    }
}
