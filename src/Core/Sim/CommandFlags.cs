using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1f-3) The flag a commander flies over his unit on the map, in place of his
    // initials: a commissioning pennant for a captain, a broad pennant for the one-star (Commodore, Rear Admiral lower half), a flag with two to
    // five stars above, each in his navy's own pattern (US, Royal Navy and the navies that kept its flags, Soviet, PLA Navy, JMSDF; the rest a
    // generic NATO blue); the player's own flag orange. Drawn here as layers of path data in a FlagWidth x FlagHeight box (the hoist on the
    // left at x 0; the staff is the layer's), pure and tested, so UI/Map/CommandMarkerLayer only paints them.
    internal static class CommandFlags
    {
        public const double FlagWidth = 26, FlagHeight = 15;

        internal enum Kind
        {
            // A captain's commissioning pennant: a long tapering streamer.
            Pennant,
            // The one-star's swallow-tailed broad pennant.
            BroadPennant,
            // An admiral's rectangular flag with his stars (2 to 5).
            StarFlag,
        }

        internal enum Pattern
        {
            Us,
            // The Royal Navy's St George's cross, and the Commonwealth navies that flew it in these years (Australia).
            Rn,
            Soviet,
            Plan,
            Jmsdf,
            // Any other navy: dark blue with white stars.
            Nato,
        }

        // One painted shape: its path and its fill (#AARRGGBB).
        internal sealed class Layer
        {
            public string Data;
            public string Fill;
        }

        // The flag of a rank (navies.json rank keys; PlayerCommander's above Vice Admiral): its kind and stars.
        public static (Kind Kind, int Stars) OfRank(string rankKey) => rankKey switch
        {
            CommanderBook.Flag1 => (Kind.BroadPennant, 1),
            CommanderBook.RearAdmiral => (Kind.StarFlag, 2),
            CommanderBook.ViceAdmiral => (Kind.StarFlag, 3),
            PlayerCommander.AdmiralKey => (Kind.StarFlag, 4),
            PlayerCommander.FleetAdmiralKey => (Kind.StarFlag, 5),
            _ => (Kind.Pennant, 0),
        };

        // The player's: by his rank's index (PlayerCommander.RankIndex).
        public static (Kind Kind, int Stars) OfRankIndex(int index) => OfRank(PlayerCommander.RankKey(index));

        // A navy's pattern by its navies.json id.
        public static Pattern PatternOf(string navyId) => navyId switch
        {
            "usn" => Pattern.Us,
            "rn" => Pattern.Rn,
            "ran" => Pattern.Rn,
            "soviet" => Pattern.Soviet,
            "plan" => Pattern.Plan,
            "jmsdf" => Pattern.Jmsdf,
            _ => Pattern.Nato,
        };

        // Its name, for the hover line: "commissioning pennant", "broad pennant", "two-star flag".
        public static string Name(Kind kind, int stars) => kind switch
        {
            Kind.Pennant => "commissioning pennant",
            Kind.BroadPennant => "broad pennant",
            _ => $"{(stars switch { 2 => "two", 3 => "three", 4 => "four", 5 => "five", _ => stars.ToString(CultureInfo.InvariantCulture) })}-star flag",
        };

        private const string White = "#FFFFFFFF", Red = "#FFC8102E", Navy = "#FF1B3A8A", Blue = "#FF2A5CAA", Yellow = "#FFFFD23F", Orange = "#FFF0A030",
            Ink = "#FF1A1205", NatoBlue = "#FF1F3F7A", SovietBlue = "#FF2E5FB0", SovietRed = "#FFD0202A", PlanRed = "#FFD8261E", Edge = "#B3000000";

        // The pennant's, the broad pennant's and the flag's outlines.
        public static string Outline(Kind kind) => kind switch
        {
            Kind.Pennant => "M 0,2 L 26,6 L 0,10 Z",
            Kind.BroadPennant => "M 0,0 L 26,0 L 19,7.5 L 26,15 L 0,15 Z",
            _ => "M 0,0 L 26,0 L 26,15 L 0,15 Z",
        };

        // The flag's layers, back to front: its field (with a thin dark edge, so it reads on any sea), its pattern, its stars or balls. The
        // player's own: the same shape all orange, its stars dark.
        public static List<Layer> Draw(Kind kind, int stars, Pattern pattern, bool player = false)
        {
            string outline = Outline(kind);
            var layers = new List<Layer> { new Layer { Data = Grow(kind), Fill = Edge } };
            if (player)
            {
                layers.Add(new Layer { Data = outline, Fill = Orange });
                if (kind != Kind.Pennant)
                    layers.Add(new Layer { Data = Stars(kind, Math.Max(1, stars)), Fill = Ink });
                return layers;
            }
            switch (kind)
            {
                case Kind.Pennant:
                    Pennant(layers, outline, pattern);
                    break;
                case Kind.BroadPennant:
                    Broad(layers, outline, pattern);
                    break;
                default:
                    Flag(layers, outline, pattern, Math.Max(2, Math.Min(5, stars)));
                    break;
            }
            return layers;
        }

        // The commissioning pennants.
        private static void Pennant(List<Layer> layers, string outline, Pattern pattern)
        {
            switch (pattern)
            {
                case Pattern.Us:
                    // Blue at the hoist with a white star, then red over white to the tip.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 8,3.23 L 26,6 L 8,6 Z", Fill = Red });
                    layers.Add(new Layer { Data = "M 0,2 L 8,3.23 L 8,8.77 L 0,10 Z", Fill = Navy });
                    layers.Add(new Layer { Data = TopBarView.Star(4, 6, 2.2), Fill = White });
                    break;
                case Pattern.Rn:
                    // White with St George's cross at the hoist.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 2.6,2.4 L 4.2,2.65 L 4.2,9.35 L 2.6,9.6 Z M 0,5.3 L 8,5.3 L 8,6.7 L 0,6.7 Z", Fill = Red });
                    break;
                case Pattern.Soviet:
                    // White with the ensign's blue band along its foot and a red star at the hoist.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 0,8 L 13,8 L 0,10 Z", Fill = SovietBlue });
                    layers.Add(new Layer { Data = TopBarView.Star(3.6, 5.2, 2.2), Fill = SovietRed });
                    break;
                case Pattern.Plan:
                    // Red with a yellow star at the hoist.
                    layers.Add(new Layer { Data = outline, Fill = PlanRed });
                    layers.Add(new Layer { Data = TopBarView.Star(3.8, 6, 2.4), Fill = Yellow });
                    break;
                case Pattern.Jmsdf:
                    // White with the red disc at the hoist and a red tail.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 16,4.46 L 26,6 L 16,7.54 Z", Fill = Red });
                    layers.Add(new Layer { Data = Disc(4.2, 6, 2.4), Fill = Red });
                    break;
                default:
                    // Dark blue with a white stripe along it.
                    layers.Add(new Layer { Data = outline, Fill = NatoBlue });
                    layers.Add(new Layer { Data = "M 2,5.4 L 22,5.4 L 22,6.6 L 2,6.6 Z", Fill = White });
                    break;
            }
        }

        // The broad pennants.
        private static void Broad(List<Layer> layers, string outline, Pattern pattern)
        {
            switch (pattern)
            {
                case Pattern.Rn:
                    // White, St George's cross, a red ball in the upper hoist.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 8.2,0 L 10.6,0 L 10.6,15 L 8.2,15 Z M 0,6.3 L 21,6.3 L 21,8.7 L 0,8.7 Z", Fill = Red });
                    layers.Add(new Layer { Data = Disc(4.1, 3.2, 1.9), Fill = Red });
                    break;
                case Pattern.Soviet:
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 0,11.5 L 22.6,11.5 L 26,15 L 0,15 Z", Fill = SovietBlue });
                    layers.Add(new Layer { Data = TopBarView.Star(6.5, 6, 3.6), Fill = SovietRed });
                    break;
                case Pattern.Plan:
                    layers.Add(new Layer { Data = outline, Fill = PlanRed });
                    layers.Add(new Layer { Data = TopBarView.Star(7, 7.5, 3.8), Fill = Yellow });
                    break;
                case Pattern.Jmsdf:
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 0,0 L 26,0 L 23.7,2.5 L 0,2.5 Z M 0,12.5 L 23.7,12.5 L 26,15 L 0,15 Z", Fill = Red });
                    layers.Add(new Layer { Data = Disc(7.5, 7.5, 2.8), Fill = Red });
                    break;
                default:
                    // US and the rest: blue, one white star.
                    layers.Add(new Layer { Data = outline, Fill = pattern == Pattern.Us ? Navy : NatoBlue });
                    layers.Add(new Layer { Data = TopBarView.Star(8, 7.5, 3.8), Fill = White });
                    break;
            }
        }

        // The flag officers' flags.
        private static void Flag(List<Layer> layers, string outline, Pattern pattern, int stars)
        {
            switch (pattern)
            {
                case Pattern.Rn:
                    // St George's cross: a Rear Admiral's two red balls (upper and lower hoist), a Vice Admiral's one, an Admiral's none.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 11.6,0 L 14.4,0 L 14.4,15 L 11.6,15 Z M 0,6.1 L 26,6.1 L 26,8.9 L 0,8.9 Z", Fill = Red });
                    if (stars <= 3)
                        layers.Add(new Layer { Data = Disc(5.6, 3, 1.9) + (stars == 2 ? " " + Disc(5.6, 12, 1.9) : ""), Fill = Red });
                    break;
                case Pattern.Soviet:
                    // The ensign's white with its blue foot, red stars.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 0,11.5 L 26,11.5 L 26,15 L 0,15 Z", Fill = SovietBlue });
                    layers.Add(new Layer { Data = Stars(Kind.StarFlag, stars, 0, 11.5), Fill = SovietRed });
                    break;
                case Pattern.Plan:
                    // The ensign: red over blue and white stripes, yellow stars.
                    layers.Add(new Layer { Data = outline, Fill = PlanRed });
                    layers.Add(new Layer { Data = "M 0,10 L 26,10 L 26,11.25 L 0,11.25 Z M 0,12.5 L 26,12.5 L 26,13.75 L 0,13.75 Z", Fill = Blue });
                    layers.Add(new Layer { Data = "M 0,11.25 L 26,11.25 L 26,12.5 L 0,12.5 Z M 0,13.75 L 26,13.75 L 26,15 L 0,15 Z", Fill = White });
                    layers.Add(new Layer { Data = Stars(Kind.StarFlag, stars, 0, 10), Fill = Yellow });
                    break;
                case Pattern.Jmsdf:
                    // Red, white and red bands, red stars on the white.
                    layers.Add(new Layer { Data = outline, Fill = White });
                    layers.Add(new Layer { Data = "M 0,0 L 26,0 L 26,3 L 0,3 Z M 0,12 L 26,12 L 26,15 L 0,15 Z", Fill = Red });
                    layers.Add(new Layer { Data = Stars(Kind.StarFlag, stars, 3, 12), Fill = Red });
                    break;
                default:
                    layers.Add(new Layer { Data = outline, Fill = pattern == Pattern.Us ? Navy : NatoBlue });
                    layers.Add(new Layer { Data = Stars(Kind.StarFlag, stars), Fill = White });
                    break;
            }
        }

        // `count` stars across the flag's field (between `top` and `bottom`; the broad pennant's left of its swallow tail): in a row up to three,
        // in two rows from four (2 + 2, 3 + 2).
        public static string Stars(Kind kind, int count, double top = 0, double bottom = FlagHeight)
        {
            double width = kind == Kind.BroadPennant ? 18 : FlagWidth;
            double height = bottom - top;
            var parts = new List<string>();
            if (count <= 3)
            {
                double r = Math.Min(height * 0.32, width / (count * 2.6));
                for (int i = 0; i < count; i++)
                    parts.Add(TopBarView.Star(width * (i + 1) / (count + 1), top + height / 2, r));
            }
            else
            {
                int upper = count - 2;
                double r = Math.Min(height * 0.2, width / (upper * 2.8));
                for (int i = 0; i < upper; i++)
                    parts.Add(TopBarView.Star(width * (i + 1) / (upper + 1), top + height * 0.3, r));
                for (int i = 0; i < 2; i++)
                    parts.Add(TopBarView.Star(width * (i + 1) / 3, top + height * 0.72, r));
            }
            return string.Join(" ", parts);
        }

        // A disc as two arcs.
        public static string Disc(double cx, double cy, double r) =>
            $"M {F(cx - r)},{F(cy)} A {F(r)},{F(r)} 0 1 1 {F(cx + r)},{F(cy)} A {F(r)},{F(r)} 0 1 1 {F(cx - r)},{F(cy)} Z";

        // The outline grown by about half a unit: the dark edge drawn under the flag.
        private static string Grow(Kind kind) => kind switch
        {
            Kind.Pennant => "M -0.6,1.3 L 27.4,6 L -0.6,10.7 Z",
            Kind.BroadPennant => "M -0.6,-0.6 L 27.3,-0.6 L 19.8,7.5 L 27.3,15.6 L -0.6,15.6 Z",
            _ => "M -0.6,-0.6 L 26.6,-0.6 L 26.6,15.6 L -0.6,15.6 Z",
        };

        private static string F(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
