using System.Collections.Generic;
using System.Linq;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // A line or a shape of a card's picture.
    public sealed class GuideShape
    {
        public Geometry Data { get; internal set; }
        public Brush Fill { get; internal set; }
        public Brush Stroke { get; internal set; }
        public double Thickness { get; internal set; }
        public string Dashes { get; internal set; }
        internal string Source;
    }

    // Words on a card's picture.
    public sealed class GuideLabel
    {
        public string Text { get; internal set; }
        public Thickness Place { get; internal set; }
        public Brush Ink { get; internal set; }
        public double Size { get; internal set; }
        public double Width { get; internal set; } = double.NaN;
        public TextAlignment Align { get; internal set; } = TextAlignment.Left;
    }

    // (The new Guide) A card's picture, 520 x 190 (GuidePanel.xaml scales it to the card): a little chart in the map's colours, a flow of boxes,
    // a key of lines or the game's own profile of a unit. Drawn from a few lines of code, no file of its own; made when its page is first shown.
    public sealed class GuidePicture
    {
        public const double PictureWidth = 520, PictureHeight = 190;

        internal static readonly Brush
            Sea = Solid(0x1E, 0x3A, 0x52), Land = Solid(0x3A, 0x4A, 0x3C), Paper = Solid(0x1B, 0x1D, 0x20), Box = Solid(0x2B, 0x2D, 0x31), Edge = Solid(0x3F, 0x41, 0x47),
            Ink = Solid(0xD7, 0xD7, 0xD7), Soft = Solid(0x94, 0x9A, 0xA1), Ours = Solid(0x7F, 0xB8, 0xFF), Theirs = Solid(0xE0, 0x50, 0x48), Amber = Solid(0xE8, 0xC0, 0x50),
            Orange = Solid(0xFF, 0x80, 0x30), Sand = Solid(0xD5, 0xA8, 0x76), Green = Solid(0x63, 0xB9, 0x70), Rail = Solid(0xC8, 0xC2, 0xB4), White = Solid(0xE8, 0xE8, 0xE8),
            OursTint = new SolidColorBrush(Color.FromArgb(0x38, 0x7F, 0xB8, 0xFF)), TheirsTint = new SolidColorBrush(Color.FromArgb(0x38, 0xE0, 0x50, 0x48)),
            AmberTint = new SolidColorBrush(Color.FromArgb(0x38, 0xE8, 0xC0, 0x50));

        private static Brush Solid(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));

        public Brush Back { get; private set; } = Paper;
        public List<GuideShape> Shapes { get; } = new List<GuideShape>();
        public List<GuideLabel> Labels { get; } = new List<GuideLabel>();
        public ImageSource Profile { get; private set; }
        public Visibility ProfileVisibility => Profile != null ? Visibility.Visible : Visibility.Collapsed;

        // A chart: sea, with the land's outlines.
        internal static GuidePicture Chart(params string[] land)
        {
            var picture = new GuidePicture { Back = Sea };
            foreach (string outline in land)
                picture.Area(outline, Land);
            return picture;
        }

        // A dark plate to draw on.
        internal static GuidePicture Plain() => new GuidePicture();

        // The game's own profile of a unit on the dark plate; empty where the game has none.
        internal static GuidePicture Unit(string unitIni) => new GuidePicture { Profile = ProfileOf?.Invoke(unitIni) };

        // The game's profiles (Kit/UnitImages), set with the campaign screen.
        internal static System.Func<string, ImageSource> ProfileOf;

        // Another ground under the drawing.
        internal GuidePicture WithBack(Brush back)
        {
            Back = back;
            return this;
        }

        // A flow of boxes, each "Name|what it does", joined by arrows, across the picture.
        internal static GuidePicture Flow(params string[] boxes) => Boxes(true, boxes);

        // The same boxes side by side, with no arrows: things to choose between.
        internal static GuidePicture Choices(params string[] boxes) => Boxes(false, boxes);

        private static GuidePicture Boxes(bool arrows, string[] boxes)
        {
            var picture = new GuidePicture();
            int count = boxes.Length;
            double gap = arrows ? 44 : 14;
            const double margin = 14, top = 60, high = 72;
            double wide = (PictureWidth - 2 * margin - gap * (count - 1)) / count;
            for (int i = 0; i < count; i++)
            {
                string[] parts = boxes[i].Split('|');
                double x = margin + i * (wide + gap);
                picture.Area($"M {N(x)},{N(top)} L {N(x + wide)},{N(top)} L {N(x + wide)},{N(top + high)} L {N(x)},{N(top + high)} Z", Box, Edge, 1);
                picture.Say(parts[0], x, top + (parts.Length > 1 ? 15 : 27), Ink, count > 3 ? 13 : 15, wide, TextAlignment.Center);
                if (parts.Length > 1)
                    picture.Say(parts[1], x, top + 38, Soft, 12, wide, TextAlignment.Center);
                if (i > 0 && arrows)
                {
                    double from = x - gap + 5, to = x - 5, mid = top + high / 2;
                    picture.Line($"M {N(from)},{N(mid)} L {N(to)},{N(mid)} M {N(to - 7)},{N(mid - 6)} L {N(to)},{N(mid)} L {N(to - 7)},{N(mid + 6)}", Sand, 2);
                }
            }
            return picture;
        }

        // A key: for each row a line in its colour and dashes, its name and what it means.
        internal static GuidePicture Key(params (string Name, string Meaning, Brush Colour, string Dashes)[] rows)
        {
            var picture = new GuidePicture();
            double step = PictureHeight / rows.Length;
            for (int i = 0; i < rows.Length; i++)
            {
                double y = step * i + step / 2;
                picture.Line($"M 26,{N(y)} L 276,{N(y)}", rows[i].Colour, 3, rows[i].Dashes);
                picture.Say(rows[i].Name, 300, y - 18, Ink, 15);
                picture.Say(rows[i].Meaning, 300, y + 1, Soft, 12);
            }
            return picture;
        }

        internal GuidePicture Area(string data, Brush fill, Brush edge = null, double thickness = 0)
        {
            Shapes.Add(new GuideShape { Source = data, Data = Geometry.Parse(data), Fill = fill, Stroke = edge, Thickness = thickness });
            return this;
        }

        internal GuidePicture Line(string data, Brush colour, double thickness = 2, string dashes = null)
        {
            Shapes.Add(new GuideShape { Source = data, Data = Geometry.Parse(data), Stroke = colour, Thickness = thickness, Dashes = dashes });
            return this;
        }

        // A filled dot, its centre at (x, y).
        internal GuidePicture Dot(double x, double y, Brush colour, double radius = 6) =>
            Area($"M {N(x - radius)},{N(y)} A {N(radius)},{N(radius)} 0 1 1 {N(x + radius)},{N(y)} A {N(radius)},{N(radius)} 0 1 1 {N(x - radius)},{N(y)} Z", colour);

        // A ring round (x, y).
        internal GuidePicture Ring(double x, double y, double radius, Brush colour, double thickness = 1.5, string dashes = null, Brush fill = null)
        {
            string circle = $"M {N(x - radius)},{N(y)} A {N(radius)},{N(radius)} 0 1 1 {N(x + radius)},{N(y)} A {N(radius)},{N(radius)} 0 1 1 {N(x - radius)},{N(y)} Z";
            Shapes.Add(new GuideShape { Source = circle, Data = Geometry.Parse(circle), Stroke = colour, Thickness = thickness, Dashes = dashes, Fill = fill });
            return this;
        }

        // A unit's mark as the map has it: a framed box with a dot.
        internal GuidePicture Mark(double x, double y, Brush colour)
        {
            Area($"M {N(x - 11)},{N(y - 8)} L {N(x + 11)},{N(y - 8)} L {N(x + 11)},{N(y + 8)} L {N(x - 11)},{N(y + 8)} Z", Paper, colour, 1.5);
            return Dot(x, y, colour, 3);
        }

        internal GuidePicture Say(string text, double x, double y, Brush ink = null, double size = 13, double width = double.NaN, TextAlignment align = TextAlignment.Left)
        {
            Labels.Add(new GuideLabel { Text = text, Place = new Thickness((float)x, (float)y, 0, 0), Ink = ink ?? Ink, Size = size, Width = width, Align = align });
            return this;
        }

        private static string N(double value) => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
    }
}
