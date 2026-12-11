using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q4.3: a map thumbnail, kept cheap) The theatre's chart for the start screen and the save
    // list. One picture a campaign (Mask: Width x Height, 16:9, the whole theatre, the Admiralty's colours: Kit/ChartTexture), made once, off the
    // game's frame (Kit/TheatreChart). What a save adds is SaveMarks in its header: the bases by holder and our groups at sea, nothing of the
    // enemy's the map doesn't show, a few hundred numbers made as it saves. Each row shows the one picture enlarged round the save's focus,
    // with those marks over it.
    internal static class SaveChart
    {
        public const int Width = 800, Height = 450;
        // How much larger a row's thumbnail shows the chart than the detail's whole theatre.
        public const double RowZoom = 2.5;
        private const double Scale = 100, BaseMark = 9, GroupMark = 13;

        // The whole theatre at the chart's shape: the longitudes shortened by the middle latitude's cosine, the room past the bounds Beyond.
        public static StartMap.Frame FrameOf(GeoBounds bounds)
        {
            double midLat = (bounds.latMin + bounds.latMax) / 2, midLon = (bounds.lonMin + bounds.lonMax) / 2;
            double squeeze = Math.Max(0.2, Math.Cos(midLat * Math.PI / 180));
            double wide = (bounds.lonMax - bounds.lonMin) * squeeze, high = bounds.latMax - bounds.latMin, shape = (double)Width / Height;
            if (wide / high < shape)
                wide = high * shape;
            else
                high = wide / shape;
            return new StartMap.Frame
            {
                LatMin = midLat - high / 2, LatMax = midLat + high / 2,
                LonMin = midLon - wide / squeeze / 2, LonMax = midLon + wide / squeeze / 2,
            };
        }

        // The chart's pixels (a new buffer: this runs off the game's thread, apart from the Admiralty's kept ones).
        public static byte[] Mask(GeoBounds bounds, Func<double, double, int> elevation)
        {
            StartMap.Frame frame = FrameOf(bounds);
            byte[] mask = StartMap.Mask(frame, elevation, Width, Height);
            AdmiraltyList.MarkBeyond(mask, frame, bounds, Width, Height);
            return mask;
        }

        // The marks saved with a campaign: every base by its holder, our groups at sea; the focus his own group in Career, else the middle of our
        // groups at sea, else of our bases.
        public static SaveMarks Marks(CampaignState state)
        {
            var ours = new List<int>();
            var theirs = new List<int>();
            var groups = new List<int>();
            double baseLat = 0, baseLon = 0, seaLat = 0, seaLon = 0;
            int ownBases = 0, atSea = 0;
            foreach (BaseDefinition b in state.Definition.bases)
            {
                string owner = state.OwnerOf(b.id);
                if (owner == null)
                    continue;
                bool own = state.IsPlayerSide(owner);
                Add(own ? ours : theirs, b.lat, b.lon);
                if (own)
                {
                    baseLat += b.lat;
                    baseLon += b.lon;
                    ownBases++;
                }
            }
            foreach (TaskForce group in state.TaskForces)
                if (group.AtSea && group.Convoy == null && state.IsPlayerSide(group.SideId))
                {
                    Add(groups, group.Position.Lat, group.Position.Lon);
                    seaLat += group.Position.Lat;
                    seaLon += group.Position.Lon;
                    atSea++;
                }
            var marks = new SaveMarks { Ours = ours.ToArray(), Theirs = theirs.ToArray(), Groups = groups.ToArray() };
            TaskForce mine = Career.On(state) && state.CareerProgress != null && state.Command != null ? Promotions.Own(state) : null;
            if (mine != null && mine.AtSea)
                Focus(marks, mine.Position.Lat, mine.Position.Lon);
            else if (atSea > 0)
                Focus(marks, seaLat / atSea, seaLon / atSea);
            else if (ownBases > 0)
                Focus(marks, baseLat / ownBases, baseLon / ownBases);
            return marks;
        }

        // The marks of a campaign as it starts (the start screen's Theatre Commander card): the bases alone.
        public static SaveMarks Marks(CampaignDefinition definition, string sideId)
        {
            var ours = new List<int>();
            var theirs = new List<int>();
            foreach (BaseDefinition b in definition.bases)
                if (b.side != null)
                    Add(b.side == sideId ? ours : theirs, b.lat, b.lon);
            return new SaveMarks { Ours = ours.ToArray(), Theirs = theirs.ToArray(), Groups = new int[0] };
        }

        private static void Add(List<int> marks, double lat, double lon)
        {
            marks.Add((int)Math.Round(lat * Scale));
            marks.Add((int)Math.Round(lon * Scale));
        }

        private static void Focus(SaveMarks marks, double lat, double lon)
        {
            marks.FocusLat = (int)Math.Round(lat * Scale);
            marks.FocusLon = (int)Math.Round(lon * Scale);
            marks.HasFocus = true;
        }

        // A point's place on the chart (pixels), its longitude brought into the frame's turn.
        public static (double X, double Y) Place(StartMap.Frame frame, double lat, double lon)
        {
            double mid = (frame.LonMin + frame.LonMax) / 2;
            while (lon < mid - 180)
                lon += 360;
            while (lon > mid + 180)
                lon -= 360;
            return StartMap.Place(frame, lat, lon, Width, Height);
        }

        // Base marks as a Path's data, squares; "" with none. (Text the view model's Geometry parses once, as a row first shows.)
        public static string BaseData(StartMap.Frame frame, int[] marks) => Data(frame, marks, BaseMark, false);

        // Group marks as diamonds.
        public static string GroupData(StartMap.Frame frame, int[] marks) => Data(frame, marks, GroupMark, true);

        private static string Data(StartMap.Frame frame, int[] marks, double size, bool diamond)
        {
            if (marks == null || marks.Length < 2)
                return "";
            var text = new StringBuilder(marks.Length * 20);
            double half = size / 2;
            for (int i = 0; i + 1 < marks.Length; i += 2)
            {
                (double x, double y) = Place(frame, marks[i] / Scale, marks[i + 1] / Scale);
                if (x < -size || y < -size || x > Width + size || y > Height + size)
                    continue;
                if (text.Length > 0)
                    text.Append(' ');
                text.Append(diamond
                    ? $"M {N(x)},{N(y - half)} L {N(x + half)},{N(y)} L {N(x)},{N(y + half)} L {N(x - half)},{N(y)} Z"
                    : $"M {N(x - half)},{N(y - half)} L {N(x + half)},{N(y - half)} L {N(x + half)},{N(y + half)} L {N(x - half)},{N(y + half)} Z");
            }
            return text.ToString();
        }

        private static string N(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

        // The move of a row's thumbnail, enlarged RowZoom times: the focus in the middle, kept inside the chart; the middle of the theatre without one.
        public static (double X, double Y) RowShift(StartMap.Frame frame, SaveMarks marks)
        {
            (double x, double y) = marks != null && marks.HasFocus ? Place(frame, marks.FocusLat / Scale, marks.FocusLon / Scale) : (Width / 2.0, Height / 2.0);
            return (Inside(Width / 2.0 - RowZoom * x, Width), Inside(Height / 2.0 - RowZoom * y, Height));
        }

        private static double Inside(double shift, int size) => Math.Min(0, Math.Max(size - RowZoom * size, shift));
    }
}
