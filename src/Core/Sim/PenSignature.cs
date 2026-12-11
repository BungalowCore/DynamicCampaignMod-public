using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Medals and ribbons had no signature) A pen signature for a citation's rule: an illegible scrawl drawn
    // from the signer's words alone (the same signer always signs the same way, another signs differently), as path data ("M x,y C ...") in a
    // box of `width` x `height` pixels. Each of his last two words is a tall looped capital and then a run of small humps, one a letter (nine
    // at most), a few of them ascenders or descenders, the whole rising a little to the right; most hands end in a stroke back under the
    // name. Nothing of it is read: no real office-holder is named by it. Pure, tested (its box, its sameness); the citation draws it in
    // blue-black ink (UI/Honours).
    internal static class PenSignature
    {
        public const int MostLetters = 9;

        public static string Scrawl(string signer, double width = 220, double height = 50)
        {
            string[] words = (signer ?? "").Split(new[] { ' ', ',', '.', '-' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 2)
                words = words.Skip(words.Length - 2).ToArray();
            if (words.Length == 0)
                words = new[] { "x" };
            uint seed = 2166136261;
            foreach (char c in signer ?? "")
                seed = (seed ^ c) * 16777619;
            if (seed == 0)
                seed = 1;
            double Roll()
            {
                seed ^= seed << 13;
                seed ^= seed >> 17;
                seed ^= seed << 5;
                return (seed & 0xFFFFFF) / (double)0x1000000;
            }

            double baseline = height * 0.70, small = height * 0.20, tall = height * 0.56;
            double unit = height * 0.30, slope = -(0.04 + 0.07 * Roll());
            // (The pen's strokes: a move's point, or a curve's two handles and its end; x from the left, y down.)
            var strokes = new List<double[]>();
            double x = unit * 0.4;
            double Line(double at, double up) => baseline + at * slope - up;
            void Move(double px, double up) => strokes.Add(new[] { px, Line(px, up) });
            void Curve(double ax, double aUp, double bx, double bUp, double ex, double eUp) =>
                strokes.Add(new[] { ax, Line(ax, aUp), bx, Line(bx, bUp), ex, Line(ex, eUp) });

            foreach (string word in words)
            {
                // The capital: up and over in a loop, then down through the line to the first letter.
                double wide = unit * (1.5 + 0.7 * Roll()), high = tall * (0.9 + 0.25 * Roll());
                Move(x, small * 0.2);
                Curve(x - wide * 0.15, high * 1.1, x + wide * 1.05, high * (0.95 + 0.2 * Roll()), x + wide * 0.5, high * 0.3);
                Curve(x + wide * 0.2, -small * 0.5, x + wide * 0.75, -small * 0.3, x + wide, small * 0.15);
                x += wide;
                int letters = Math.Min(word.Length, MostLetters) - 1;
                for (int i = 0; i < letters; i++)
                {
                    double w = unit * (0.42 + 0.4 * Roll()), kind = Roll(), end = small * (0.25 * Roll() - 0.05);
                    if (kind < 0.15)
                    {
                        // An ascender: a narrow loop up and back.
                        double up = tall * (0.7 + 0.3 * Roll());
                        Curve(x + w * 0.9, up, x - w * 0.1, up * 1.05, x + w * 0.55, small * 0.3);
                        Curve(x + w * 0.7, -small * 0.1, x + w * 0.9, 0, x + w, end);
                    }
                    else if (kind < 0.26)
                    {
                        // A descender: a loop under the line.
                        double down = small * (1.0 + 0.6 * Roll());
                        Curve(x + w * 0.5, small * 0.9, x + w * 0.9, -down, x + w * 0.3, -down * 0.9);
                        Curve(x - w * 0.1, -down * 0.6, x + w * 0.7, small * 0.2, x + w, end);
                    }
                    else
                    {
                        // A plain letter: a hump, some higher than others.
                        double up = small * (0.5 + 0.8 * Roll());
                        Curve(x + w * 0.2, up, x + w * 0.75, up * (0.9 + 0.2 * Roll()), x + w, end);
                    }
                    x += w;
                }
                x += unit * (0.55 + 0.35 * Roll());
            }
            // The stroke back under the name, three hands in four.
            if (Roll() < 0.75)
            {
                double back = x * (0.45 + 0.35 * Roll());
                Move(x - unit * 0.6, small * 0.5);
                Curve(x + unit * 0.9, small * 1.4, x - back * 0.3, -small * (1.3 + 0.5 * Roll()), x - back, -small * (0.8 + 0.4 * Roll()));
            }

            // Fitted into the box: narrowed when too long, never stretched; the line it rises by kept inside the height.
            double right = strokes.Max(p => Enumerable.Range(0, p.Length / 2).Max(i => p[i * 2])), left = strokes.Min(p => Enumerable.Range(0, p.Length / 2).Min(i => p[i * 2]));
            double top = strokes.Min(p => Enumerable.Range(0, p.Length / 2).Min(i => p[i * 2 + 1])), bottom = strokes.Max(p => Enumerable.Range(0, p.Length / 2).Max(i => p[i * 2 + 1]));
            double sx = Math.Min(1, width / Math.Max(1, right - left)), sy = Math.Min(1, height / Math.Max(1, bottom - top));
            var data = new StringBuilder();
            foreach (double[] p in strokes)
            {
                data.Append(p.Length == 2 ? "M " : "C ");
                for (int i = 0; i < p.Length; i += 2)
                {
                    double px = (p[i] - left) * sx, py = (p[i + 1] - top) * sy;
                    data.Append(px.ToString("0.#", CultureInfo.InvariantCulture)).Append(',').Append(py.ToString("0.#", CultureInfo.InvariantCulture)).Append(' ');
                }
            }
            return data.ToString().TrimEnd();
        }
    }
}
