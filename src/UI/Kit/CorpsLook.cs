using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework Q1.5) The land war's corps look, one definition for the map (Map/FrontLayer), the corps card (Corps/CorpsCardViewModel) and the
    // Fronts window (Strategy/FrontsViewModel): the APP-6 type symbols (drawn in a frame's 22 x 13 inside, parsed once), the frames' fills
    // (ours the APP-6 friendly blue, the enemy's hostile red, cut off grey), the posture chips' words, grounds and inks (package I),
    // and a figure's colour (green from 70 %, amber from 45 %, else red: the card's).)
    public static class CorpsLook
    {
        private const string Cross = "M 0 0 L 22 13 M 22 0 L 0 13";
        private const string Track = "M 7 3.5 L 15 3.5 A 3 3 0 0 1 15 9.5 L 7 9.5 A 3 3 0 0 1 7 3.5 Z";
        private const string Wave = "M 4 10.5 Q 7.5 8.5 11 10.5 Q 14.5 12.5 18 10.5";
        private const string Canopy = "M 7 13 A 4 3 0 0 1 15 13";
        private static readonly Dictionary<string, Geometry> Symbols = new Dictionary<string, Geometry>();

        // (The figures' rule: green from GoodFrom, amber from FairFrom, else red.)
        public const double GoodFrom = 70, FairFrom = 45;

        private static SolidColorBrush _good, _fair, _poor, _friendly, _hostile, _cut;
        private static Dictionary<CorpsPosture, (string, Brush, Brush)> _chips;

        private static SolidColorBrush Solid(byte r, byte g, byte b) => new SolidColorBrush(Color.FromArgb(255, r, g, b));

        public static SolidColorBrush Good => _good ??= Solid(0x86, 0xCF, 0x6C);
        public static SolidColorBrush Fair => _fair ??= Solid(0xF0, 0xA0, 0x30);
        public static SolidColorBrush Poor => _poor ??= Solid(0xFF, 0x6B, 0x5C);
        // (APP-6's fills as the map draws them: friendly "crystal blue" #80E0FF, hostile "salmon" #FF8080, cut off grey.)
        public static SolidColorBrush FriendlyFill => _friendly ??= Solid(0x80, 0xE0, 0xFF);
        public static SolidColorBrush HostileFill => _hostile ??= Solid(0xFF, 0x80, 0x80);
        public static SolidColorBrush CutFill => _cut ??= Solid(0x9A, 0xAA, 0xB2);

        // A type's APP-6 symbol, in the frame's 22 x 13 inside (parsed once).
        public static Geometry SymbolOf(string type)
        {
            if (!Symbols.TryGetValue(type ?? "", out Geometry geometry))
            {
                Symbols[type ?? ""] = geometry = Geometry.Parse(DataOf(type));
            }
            return geometry;
        }

        // ((Land unit plates; the NATO symbols fill the rectangle) A type's symbol filling a
        // w x h box (the stroke keeps its width): APP-6's infantry saltire corner to corner of the frame's inside, the armour oval across most of
        // it. Parsed once a type and size (the plates use a few sizes).
        private static readonly Dictionary<(string, int, int), Geometry> Sized = new Dictionary<(string, int, int), Geometry>();

        // (Built from path data already scaled to w x h, never by writing a Transform onto a parsed geometry (it may be
        // frozen). The drawings, in a 26 x 12 frame: the saltire corner to corner, armour an ellipse
        // 17 x 8.2 at the middle, airborne the saltire with a double scallop at the foot, marines the saltire with CorpsLook's wave.)
        public static Geometry SymbolSized(string type, double w, double h)
        {
            var key = (type ?? "", (int)System.Math.Round(w * 10), (int)System.Math.Round(h * 10));
            if (!Sized.TryGetValue(key, out Geometry geometry))
                Sized[key] = geometry = Geometry.Parse(FrameData(type, w / 26, h / 12));
            return geometry;
        }

        // ((Land unit plates) The enemy diamond's symbol, in the 18 x 18 diamond's own box: the saltire in its
        // inner square, armour an ellipse 8 x 5 at its middle, mechanised both, every other type the saltire.)
        // ((The enemy's plate large enough to read, with NATO symbols) At the diamond's size (its 18 x 18 drawing scaled to
        // `size` in the path data itself, never by a transform), and the diamond itself at that size.)
        private static readonly Dictionary<(string, int), Geometry> Diamonds = new Dictionary<(string, int), Geometry>();
        private static readonly Dictionary<int, Geometry> DiamondFrames = new Dictionary<int, Geometry>();

        public static Geometry DiamondSymbol(string type, double size = 18)
        {
            string kind = type == "armour" || type == "mechanised" ? type : "";
            var key = (kind, (int)System.Math.Round(size * 10));
            if (!Diamonds.TryGetValue(key, out Geometry geometry))
            {
                double k = size / 18;
                string saltire = $"M {N(5.2 * k)} {N(5.2 * k)} L {N(12.8 * k)} {N(12.8 * k)} M {N(12.8 * k)} {N(5.2 * k)} L {N(5.2 * k)} {N(12.8 * k)}";
                string oval = Ellipse(9 * k, 9 * k, 4 * k, 2.5 * k);
                Diamonds[key] = geometry = Geometry.Parse(kind == "armour" ? oval : kind == "mechanised" ? saltire + " " + oval : saltire);
            }
            return geometry;
        }

        // The APP-6 hostile diamond `size` across, its corners half a pixel in (the 1 px frame inside the box).
        public static Geometry DiamondFrame(double size)
        {
            int key = (int)System.Math.Round(size * 10);
            if (!DiamondFrames.TryGetValue(key, out Geometry geometry))
            {
                double h = size / 2;
                DiamondFrames[key] = geometry = Geometry.Parse($"M {N(h)} 0.5 L {N(size - 0.5)} {N(h)} L {N(h)} {N(size - 0.5)} L 0.5 {N(h)} Z");
            }
            return geometry;
        }

        private static string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        private static string Ellipse(double cx, double cy, double rx, double ry) =>
            $"M {N(cx - rx)} {N(cy)} A {N(rx)} {N(ry)} 0 1 0 {N(cx + rx)} {N(cy)} A {N(rx)} {N(ry)} 0 1 0 {N(cx - rx)} {N(cy)} Z";

        private static string FrameData(string type, double sx, double sy)
        {
            string P(double x, double y) => N(x * sx) + " " + N(y * sy);
            string saltire = $"M {P(0, 0)} L {P(26, 12)} M {P(26, 0)} L {P(0, 12)}";
            string oval = Ellipse(13 * sx, 6 * sy, 8.5 * sx, 4.1 * sy);
            return type switch
            {
                "armour" => oval,
                "mechanised" => saltire + " " + oval,
                "airborne" => saltire + $" M {P(7.5, 11.4)} Q {P(10.25, 7.6)} {P(13, 11.4)} Q {P(15.75, 7.6)} {P(18.5, 11.4)}",
                "marines" => saltire + $" M {P(4.73, 9.69)} Q {P(8.86, 7.85)} {P(13, 9.69)} Q {P(17.14, 11.54)} {P(21.27, 9.69)}",
                _ => saltire,
            };
        }

        private static string DataOf(string type) => type switch
        {
            "armour" => Track,
            "mechanised" => Cross + " " + Track,
            "marines" => Cross + " " + Wave,
            "airborne" => Cross + " " + Canopy,
            _ => Cross,
        };

        // A posture's chip: its word (caps), its ground, its ink.
        internal static (string Word, Brush Back, Brush Ink) Chip(CorpsPosture posture)
        {
            _chips ??= new Dictionary<CorpsPosture, (string, Brush, Brush)>
            {
                [CorpsPosture.Holding] = ("HOLDING", Solid(0x33, 0x46, 0x5A), Solid(0xBF, 0xE6, 0xFF)),
                [CorpsPosture.Attacking] = ("ATTACKING", Solid(0x5A, 0x3D, 0x1C), Solid(0xFF, 0xC9, 0x8A)),
                [CorpsPosture.Reserve] = ("IN RESERVE", Solid(0x33, 0x36, 0x3A), Solid(0xB4, 0xB8, 0xBC)),
                [CorpsPosture.Withdrawing] = ("WITHDRAWING", Solid(0x5A, 0x2A, 0x28), Solid(0xFF, 0xAA, 0xA2)),
                [CorpsPosture.CutOff] = ("CUT OFF", Solid(0x4A, 0x4A, 0x4A), Solid(0xFF, 0xD7, 0x5E)),
            };
            return _chips[posture];
        }

        // A figure's colour (the card's: green from 70 %, amber from 45 %, else red).
        public static Brush Figure(double value) => value >= GoodFrom ? Good : value >= FairFrom ? Fair : Poor;
    }
}
