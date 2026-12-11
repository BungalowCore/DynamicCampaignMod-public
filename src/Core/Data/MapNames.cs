using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace DynamicCampaignMod.Core.Data
{
    // ((F13) The names on the campaign map: the oceans, seas, gulfs, bays and straits
    // curved along the water, in blue italics, letter-spaced, sized by the water's size; on land the countries only, in muted dark spaced
    // capitals. A campaign opts in (a campaign made by someone else keeps its own labels): its own map_names.json beside its
    // campaign.json, else campaign.json "mapNames" naming a theatre's file, <mod>/map_names/<mapNames>.json ("pacific", "atlantic"; ours
    // three set it). Never by the weather's theatre alone. A campaign with neither keeps its campaign.json "labels" (the game's plain
    // labels, as before), and so does one whose names don't come up on the map (UI/Map/NameLayer clears the game's labels only once its
    // own are attached). Each name: its text, its kind and its curve, 2 to 4 [lat, lon] points the text follows (a smooth
    // curve through them, left to right on the screen whichever way they are given); for a country, its middle and slant. Drawn by
    // UI/Map/NameLayer, which fades each in and out with the zoom (Style: its kind's band, in pixels per degree of longitude; a water's
    // name also only once it fits its water).
    public sealed class MapNamesDefinition
    {
        public const string CampaignFile = "map_names.json", Folder = "map_names";
        public static readonly string[] Kinds = { "ocean", "sea", "gulf", "bay", "strait", "country" };

        public string theatre;
        // The colours (#AARRGGBB or #RRGGBB): the waters' names and the countries'.
        // (#8FB8E6 at 90 %, #2F3A2C at 75 %.)
        public string seaColour = "#E68FB8E6";
        public string landColour = "#BF2F3A2C";
        public List<MapName> names = new List<MapName>();

        [JsonIgnore] public string FilePath;

        // The names a campaign opted into, or null when it has none to draw.
        public static MapNamesDefinition For(CampaignDefinition campaign)
        {
            string found = FileFor(campaign?.FilePath, campaign?.mapNames);
            return found == null ? null : Load(found);
        }

        // The file a campaign's names come from, or null: its own map_names.json, else the theatre's file its campaign.json "mapNames"
        // names (a plain id: letters, digits, '_' and '-') in the mod's map_names folder. ((Campaign editor on the globe) A
        // player's own campaign isn't in a mod's folder: the theatre's file of CommanderBook.Fallback's (the mod's own folder) then, as its
        // commanders and awards.)
        public static string FileFor(string campaignFile, string optedIn)
        {
            if (string.IsNullOrWhiteSpace(campaignFile))
                return null;
            string folder = Path.GetDirectoryName(Path.GetFullPath(campaignFile)) ?? "";
            var candidates = new List<string> { Path.Combine(folder, CampaignFile) };
            // (<mod>/dynamic_campaigns/<campaign>/campaign.json: the mod's folder two up.)
            string mod = Path.GetDirectoryName(Path.GetDirectoryName(folder) ?? "");
            string id = optedIn?.Trim();
            if (!string.IsNullOrEmpty(id) && id.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '-'))
                foreach (string root in new[] { mod, CommanderBook.Fallback })
                    if (!string.IsNullOrEmpty(root))
                        candidates.Add(Path.Combine(root, Folder, id + ".json"));
            return candidates.FirstOrDefault(File.Exists);
        }

        public static MapNamesDefinition Load(string path)
        {
            MapNamesDefinition names = JsonConvert.DeserializeObject<MapNamesDefinition>(File.ReadAllText(path)) ?? new MapNamesDefinition();
            names.FilePath = path;
            names.Validate();
            return names;
        }

        public void Validate()
        {
            names ??= new List<MapName>();
            foreach (MapName name in names)
            {
                if (string.IsNullOrWhiteSpace(name?.name))
                    throw new InvalidDataException($"{FilePath}: a name without its \"name\".");
                if (!Kinds.Contains(name.kind))
                    throw new InvalidDataException($"{FilePath}: \"{name.name}\" has kind \"{name.kind}\"; one of {string.Join(", ", Kinds)}.");
                if (name.curve == null || name.curve.Count < 1 || name.curve.Count > 4 || name.curve.Any(p => p == null || p.Length != 2
                        || p[0] < -90 || p[0] > 90 || double.IsNaN(p[1])))
                    throw new InvalidDataException($"{FilePath}: \"{name.name}\" needs a \"curve\" of 1 to 4 [lat, lon] points.");
                if (name.curve.Count < 2 && name.kind != "country")
                    throw new InvalidDataException($"{FilePath}: \"{name.name}\" (a water) needs at least two curve points.");
            }
            if (ColourOf(seaColour) == null || ColourOf(landColour) == null)
                throw new InvalidDataException($"{FilePath}: \"seaColour\" and \"landColour\" are #AARRGGBB or #RRGGBB.");
        }

        // A colour as (a, r, g, b), or null if not one.
        public static (byte A, byte R, byte G, byte B)? ColourOf(string text)
        {
            string hex = text?.Trim().TrimStart('#');
            if (hex == null || (hex.Length != 6 && hex.Length != 8) || !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out uint v))
                return null;
            if (hex.Length == 6)
                v |= 0xFF000000;
            return ((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }
    }

    public sealed class MapName
    {
        public string name;
        public string kind;
        public List<double[]> curve = new List<double[]>();
        // (Optional) the font size in pixels, and the zoom band (pixels per degree of longitude) instead of the kind's.
        public double? size;
        public double? minPpd, maxPpd;

        [JsonIgnore] public bool IsWater => kind != "country";
    }

    // How a kind of name is drawn and when it shows, and its letters laid along its curve (pure: tested in MapNamesTests).
    public static class MapNameStyle
    {
        // A kind's font size (px), letter spacing (a share of the size, added after each letter) and zoom band: faded in from FadeIn to Full
        // pixels per degree of longitude, shown until Out, gone by Gone. (The campaign's opening view is 22 px a degree; each zoom step x2.)
        public readonly struct Style
        {
            public readonly double Size, Spacing, FadeIn, Full, Out, Gone;

            public Style(double size, double spacing, double fadeIn, double full, double outAt, double gone) =>
                (Size, Spacing, FadeIn, Full, Out, Gone) = (size, spacing, fadeIn, full, outAt, gone);
        }

        public static Style Of(string kind)
        {
            switch (kind)
            {
                case "ocean": return new Style(20, 0.45, 2, 3, 28, 40);
                case "sea": return new Style(15, 0.30, 4, 6, 70, 100);
                case "gulf": return new Style(12.5, 0.22, 10, 14, 120, 170);
                // (Hidden at the opening view, 22: they fade in from 24, once zoomed in a little.)
                case "bay": return new Style(11, 0.18, 24, 32, 160, 220);
                case "strait": return new Style(11, 0.18, 24, 32, 160, 220);
                default: return new Style(13, 0.35, 3, 4.5, 90, 130);
            }
        }

        // The name's opacity (0..1) at `ppd` pixels per degree of longitude: its band (the name's own minPpd/maxPpd, when given, moving the
        // band's edges), and for a water, how well its text fits its curve (fit: the curve's length over the text's width; faded in from
        // 0.75 to 1).
        public static double Opacity(MapName name, double ppd, double fit)
        {
            Style s = Of(name.kind);
            double fadeIn = s.FadeIn, full = s.Full, outAt = s.Out, gone = s.Gone;
            if (name.minPpd is double min)
                (fadeIn, full) = (min / 1.5, min);
            if (name.maxPpd is double max)
                (outAt, gone) = (max, max * 1.4);
            double band = Ramp(ppd, fadeIn, full) * (1 - Ramp(ppd, outAt, gone));
            if (name.IsWater)
                band *= Ramp(fit, 0.75, 1.0);
            return band;
        }

        private static double Ramp(double x, double from, double to) =>
            x <= from ? 0 : x >= to ? 1 : (x - from) / (to - from);

        // A smooth curve through the points (Catmull-Rom, `perSegment` steps between two points; two points: their line), in screen pixels.
        public static List<(double X, double Y)> Curve(IReadOnlyList<(double X, double Y)> points, int perSegment = 12)
        {
            var result = new List<(double, double)>();
            if (points.Count == 0)
                return result;
            if (points.Count == 1)
            {
                result.Add(points[0]);
                return result;
            }
            for (int i = 0; i < points.Count - 1; i++)
            {
                var p0 = points[Math.Max(0, i - 1)];
                var p1 = points[i];
                var p2 = points[i + 1];
                var p3 = points[Math.Min(points.Count - 1, i + 2)];
                for (int step = 0; step < perSegment; step++)
                {
                    double t = (double)step / perSegment, t2 = t * t, t3 = t2 * t;
                    double x = 0.5 * (2 * p1.X + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3);
                    double y = 0.5 * (2 * p1.Y + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);
                    result.Add((x, y));
                }
            }
            result.Add(points[points.Count - 1]);
            return result;
        }

        public static double Length(IReadOnlyList<(double X, double Y)> curve)
        {
            double length = 0;
            for (int i = 1; i < curve.Count; i++)
                length += Math.Sqrt(Sq(curve[i].X - curve[i - 1].X) + Sq(curve[i].Y - curve[i - 1].Y));
            return length;
        }

        private static double Sq(double v) => v * v;

        // The letters laid along a curve (screen pixels, y down), centred on it, reading left to right (the curve turned round when it runs
        // right to left), each at its middle with the curve's slant there in degrees; past the curve's ends, along its end's direction. A
        // single point: the letters in a level line through it. `widths`: each letter's width; `spacing`: pixels added after each letter.
        public static List<(double X, double Y, double AngleDeg)> Lay(IReadOnlyList<(double X, double Y)> curve, IReadOnlyList<double> widths, double spacing)
        {
            var laid = new List<(double, double, double)>(widths.Count);
            double total = widths.Sum() + spacing * Math.Max(0, widths.Count - 1);
            if (curve.Count == 0 || widths.Count == 0)
                return laid;
            List<(double X, double Y)> path = curve.ToList();
            if (path.Count == 1)
                path.Add((path[0].X + 1, path[0].Y));
            if (path[path.Count - 1].X < path[0].X)
                path.Reverse();
            var along = new double[path.Count];
            for (int i = 1; i < path.Count; i++)
                along[i] = along[i - 1] + Math.Sqrt(Sq(path[i].X - path[i - 1].X) + Sq(path[i].Y - path[i - 1].Y));
            double length = along[path.Count - 1];
            double s = (length - total) / 2;
            foreach (double w in widths)
            {
                laid.Add(At(path, along, s + w / 2));
                s += w + spacing;
            }
            return laid;
        }

        // ((Globe map, package 4: place names curved, as on the flat map) On the globe a name is laid out in its own
        // plane: azimuthal equidistant about its middle (the middle of its curve's box, in the file's continuous longitudes: never wrapped at 180,
        // pacific.json's North Pacific runs 150..182), each point at its bearing and great-circle distance from the middle times `pxPerRadian`
        // (pixels a radian at the zoom: the view's scale times the Earth's radius), x east, y down, as screen pixels. Then Curve and Lay as on
        // the flat map, unchanged, and each letter back onto the sphere (FromPlane). Nothing in it depends on the camera's centre: a pan never
        // lays a name out again.
        public static List<(double X, double Y)> PlaneCurve(IReadOnlyList<double[]> curve, double pxPerRadian, out double midLat, out double midLon)
        {
            double minLat = double.MaxValue, maxLat = double.MinValue, minLon = double.MaxValue, maxLon = double.MinValue;
            foreach (double[] p in curve)
                (minLat, maxLat, minLon, maxLon) = (Math.Min(minLat, p[0]), Math.Max(maxLat, p[0]), Math.Min(minLon, p[1]), Math.Max(maxLon, p[1]));
            (midLat, midLon) = curve.Count > 0 ? ((minLat + maxLat) / 2, (minLon + maxLon) / 2) : (0, 0);
            var points = new List<(double X, double Y)>(curve.Count);
            foreach (double[] p in curve)
            {
                double d = Geo.GlobeFraming.Distance(midLat, midLon, p[0], p[1]) * pxPerRadian, b = Geo.GlobeFraming.Bearing(midLat, midLon, p[0], p[1]) * Math.PI / 180;
                points.Add((d * Math.Sin(b), -d * Math.Cos(b)));
            }
            return points;
        }

        // Each laid letter (Lay's pixels in the name's plane) back on the sphere: its place, and its baseline's bearing there (degrees clockwise
        // from north: the initial great-circle bearing from the letter to a point a pixel further along its laid baseline), which the game's
        // MapPanel.SetBearing turns into the screen's angle wherever the globe is turned (the projection is not
        // conformal, so the letter carries the baseline's own bearing). Longitudes in the middle's turn.
        public static List<(double Lat, double Lon, double BearingDeg)> FromPlane(IReadOnlyList<(double X, double Y, double AngleDeg)> laid, double midLat, double midLon,
                                                                                 double pxPerRadian)
        {
            var result = new List<(double, double, double)>(laid.Count);
            foreach (var (x, y, angle) in laid)
            {
                var at = Back(x, y, midLat, midLon, pxPerRadian);
                double a = angle * Math.PI / 180;
                var ahead = Back(x + Math.Cos(a), y + Math.Sin(a), midLat, midLon, pxPerRadian);
                result.Add((at.Lat, at.Lon, Geo.GlobeFraming.Bearing(at.Lat, at.Lon, ahead.Lat, ahead.Lon)));
            }
            return result;
        }

        private static (double Lat, double Lon) Back(double x, double y, double midLat, double midLon, double pxPerRadian) =>
            Geo.GlobeFraming.Offset(midLat, midLon, Math.Atan2(x, -y) * 180 / Math.PI, Math.Sqrt(x * x + y * y) / pxPerRadian);

        // (The tests' whole of it: a name's curve laid on the globe at `pxPerRadian`.)
        public static List<(double Lat, double Lon, double BearingDeg)> LayOnGlobe(IReadOnlyList<double[]> curve, IReadOnlyList<double> widths, double spacing, double pxPerRadian)
        {
            List<(double X, double Y)> plane = PlaneCurve(curve, pxPerRadian, out double midLat, out double midLon);
            return FromPlane(Lay(Curve(plane), widths, spacing), midLat, midLon, pxPerRadian);
        }

        // The point at arc length `s` on the path and its slant (beyond an end: along the end's leg).
        private static (double X, double Y, double AngleDeg) At(List<(double X, double Y)> path, double[] along, double s)
        {
            int n = path.Count;
            int leg = 1;
            while (leg < n - 1 && along[leg] < s)
                leg++;
            var a = path[leg - 1];
            var b = path[leg];
            double legLength = along[leg] - along[leg - 1];
            double dx = b.X - a.X, dy = b.Y - a.Y;
            if (legLength < 1e-9)
                return (a.X, a.Y, 0);
            double t = (s - along[leg - 1]) / legLength;
            return (a.X + dx * t, a.Y + dy * t, Math.Atan2(dy, dx) * 180 / Math.PI);
        }
    }
}
