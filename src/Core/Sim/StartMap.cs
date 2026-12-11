using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1d: the start choice as a map with pins plus a card for the selected start) The Career setup screen's little map,
    // pure: the frame round a nation's starts (their extent and a margin, widened to the map's shape, kept inside the campaign's bounds), where
    // a point falls on it, and its land and sea drawn from the game's heightmap (the same the campaign's sea routing reads, Geo/Heightmap: the
    // campaign map's own rendering can't be embedded in the game's menu, which has no map scene). The view paints the mask into a texture and
    // sets the pins over it (UI/Start/CareerSetupViewModel).
    internal static class StartMap
    {
        // The map's box on the setup screen (pixels): twice as wide as high.
        public const int Width = 600, Height = 300;
        // (Degrees round the starts; and the least span shown, so that a lone start or two close together still show their coasts.)
        public const double MarginDeg = 5, LeastLatSpanDeg = 14;

        // What the map shows: latitudes and longitudes (longitudes as the campaign counts them, past 180 in the Pacific).
        public sealed class Frame
        {
            public double LatMin, LatMax, LonMin, LonMax;
        }

        // A start's point: its sea area's, or its airfield's.
        public static (double Lat, double Lon)? PointOf(CampaignDefinition definition, CareerStartDefinition start)
        {
            if (start == null)
                return null;
            if (start.lat is double lat && start.lon is double lon)
                return (lat, lon);
            return definition?.Base(start.@base ?? "") is BaseDefinition b ? (b.lat, b.lon) : ((double, double)?)null;
        }

        // The frame round the points: their extent and MarginDeg, at least LeastLatSpanDeg high, widened (or heightened) to the box's shape
        // with the longitudes shortened by the middle latitude's cosine (so coasts keep their shape), then moved inside `bounds` (cut to them
        // where it is wider).
        public static Frame FrameOf(IEnumerable<(double Lat, double Lon)> points, GeoBounds bounds, int width = Width, int height = Height)
        {
            List<(double Lat, double Lon)> list = (points ?? Enumerable.Empty<(double, double)>()).ToList();
            if (list.Count == 0)
                list.Add(((bounds.latMin + bounds.latMax) / 2, (bounds.lonMin + bounds.lonMax) / 2));
            double latMin = list.Min(p => p.Lat) - MarginDeg, latMax = list.Max(p => p.Lat) + MarginDeg;
            double lonMin = list.Min(p => p.Lon) - MarginDeg, lonMax = list.Max(p => p.Lon) + MarginDeg;
            if (latMax - latMin < LeastLatSpanDeg)
            {
                double mid = (latMin + latMax) / 2;
                latMin = mid - LeastLatSpanDeg / 2;
                latMax = mid + LeastLatSpanDeg / 2;
            }
            double aspect = (double)width / height;
            double cos = Math.Max(0.2, Math.Cos((latMin + latMax) / 2 * Math.PI / 180));
            double lonSpan = lonMax - lonMin, latSpan = latMax - latMin;
            if (lonSpan * cos / latSpan < aspect)
            {
                double wanted = latSpan * aspect / cos, mid = (lonMin + lonMax) / 2;
                lonMin = mid - wanted / 2;
                lonMax = mid + wanted / 2;
            }
            else
            {
                double wanted = lonSpan * cos / aspect, mid = (latMin + latMax) / 2;
                latMin = mid - wanted / 2;
                latMax = mid + wanted / 2;
            }
            (latMin, latMax) = Inside(latMin, latMax, bounds.latMin, bounds.latMax);
            (lonMin, lonMax) = Inside(lonMin, lonMax, bounds.lonMin, bounds.lonMax);
            return new Frame { LatMin = latMin, LatMax = latMax, LonMin = lonMin, LonMax = lonMax };
        }

        // ((Rework M1g-1: the card now under the chart, BriefRoom 0: the frame is FrameOf's over the whole chart; the room kept for
        // a layout that wants a card over the chart again.)
        // ((Rework M1f-2: a large chart with the briefing card over its right side) The Orders step's chart: ChartWidth x
        // ChartHeight, the starts framed in its left part (FrameOf over the width less BriefRoom), the frame then widened east to the whole width
        // at the same scale, so the sea and coasts run on under the briefing card and no pin falls under it. Never moved west to stay inside the
        // campaign's bounds (that would slide the pins under the card): a part past the bounds, where the heightmap has nothing, is painted as
        // beyond the theatre (BeyondTheatre).
        // ((Rework M1g-1: the briefing card under the chart) The chart the shape of its room on the
        // Orders step at 1920 x 1080 (about 740 x 510), the room it keeps clear on its right none: the starts framed over the whole width.)
        public const int ChartWidth = 1000, ChartHeight = 690, BriefRoom = 0;

        public static Frame ChartFrame(IEnumerable<(double Lat, double Lon)> points, GeoBounds bounds, int width = ChartWidth, int height = ChartHeight, int briefRoom = BriefRoom)
        {
            int left = Math.Max(1, width - briefRoom);
            Frame frame = FrameOf(points, bounds, left, height);
            frame.LonMax = frame.LonMin + (frame.LonMax - frame.LonMin) * width / left;
            return frame;
        }

        // Whether a chart column (x of `width`) lies east of the campaign's bounds: no heightmap there.
        public static bool BeyondTheatre(Frame frame, GeoBounds bounds, int x, int width = ChartWidth) =>
            frame.LonMin + (x + 0.5) / width * (frame.LonMax - frame.LonMin) > bounds.lonMax;

        // A span moved to lie inside [low, high] when it is no wider; a wider one cut to it (the heightmap has nothing outside the bounds: a
        // nation's starts spread over the whole theatre, Hold the Gap's US from the Barents to the Black Sea, get the theatre a little squeezed
        // rather than a band of nothing).
        private static (double, double) Inside(double from, double to, double low, double high)
        {
            double span = to - from;
            if (span >= high - low)
                return (low, high);
            if (from < low)
                return (low, low + span);
            if (to > high)
                return (high - span, high);
            return (from, to);
        }

        // Where a point falls on the map (pixels from its top left).
        public static (double X, double Y) Place(Frame frame, double lat, double lon, int width = Width, int height = Height) =>
            ((lon - frame.LonMin) / (frame.LonMax - frame.LonMin) * width, (frame.LatMax - lat) / (frame.LatMax - frame.LatMin) * height);

        // Each pixel's kind, row by row from the top: Sea, Land, or Coast (land beside the sea, drawn lighter). `elevation` the heightmap's
        // (metres, below 0 water: Heightmap.At).
        public const byte Sea = 0, Land = 1, Coast = 2;

        public static byte[] Mask(Frame frame, Func<double, double, int> elevation, int width = Width, int height = Height) =>
            Mask(frame, elevation, width, height, new bool[width * height], new byte[width * height]);

        // ((Rework Q1.8) The same into the caller's buffers (width x height each, the mask's cleared here): the Admiralty's chart keeps
        // its own, made once.)
        public static byte[] Mask(Frame frame, Func<double, double, int> elevation, int width, int height, bool[] land, byte[] mask)
        {
            Array.Clear(mask, 0, width * height);
            for (int y = 0; y < height; y++)
            {
                double lat = frame.LatMax - (y + 0.5) / height * (frame.LatMax - frame.LatMin);
                for (int x = 0; x < width; x++)
                    land[y * width + x] = elevation(lat, frame.LonMin + (x + 0.5) / width * (frame.LonMax - frame.LonMin)) >= 0;
            }
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    if (!land[i])
                        continue;
                    bool coast = x > 0 && !land[i - 1] || x < width - 1 && !land[i + 1] || y > 0 && !land[i - width] || y < height - 1 && !land[i + width];
                    mask[i] = coast ? Coast : Land;
                }
            return mask;
        }
    }
}
