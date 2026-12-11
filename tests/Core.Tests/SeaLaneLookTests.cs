using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

// (The sea lanes were hard to see, the red ones practically invisible.) The sea
// lanes' earlier colours and alphas again, for both sides; the widths and dashes unchanged; the hover bands as
// they were. The lanes are drawn by the game's line renderer (UI/Map/GlobeLanes), so the figures are read from the source and the ink they
// give worked out here: alpha x the thinning under the renderer's least width (GlobeLines.ThinAlpha) x the dash's share of its period.
// How it looks on the globe, day side and night side, over fog, can only be judged in the game.
internal static class SeaLaneLookTests
{
    private static string Source(params string[] path)
    {
        string src = Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src");
        return File.ReadAllText(Path.Combine(src, Path.Combine(path)));
    }

    private static double Number(string text, string name)
    {
        Match m = Regex.Match(text, @"\b" + Regex.Escape(name) + @" = (\d+(\.\d+)?)f?\b");
        Assert.True(m.Success, $"(not found: {name})");
        return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    // Relative luminance of a colour (sRGB), before its alpha.
    private static double Luminance(int rgb)
    {
        double Channel(int c)
        {
            double s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(rgb >> 16 & 255) + 0.7152 * Channel(rgb >> 8 & 255) + 0.0722 * Channel(rgb & 255);
    }

    // The four colours are the ones from before the fade, the bands under the mouse untouched.
    public static void TheLanesColoursAreThoseFromBeforeTheFade()
    {
        string layer = Source("UI", "Map", "LaneLayer.cs");
        Assert.True(layer.Contains("OurLane = Color.FromArgb(255, 0x7F, 0xB8, 0xFF), OurContested = Color.FromArgb(255, 0xE8, 0xC0, 0x50),"), "ours: blue 7FB8FF, contested amber E8C050, at full strength (1.0.4)");
        Assert.True(layer.Contains("OurInterdicted = Color.FromArgb(255, 0xFF, 0x80, 0x30), EnemyLane = Color.FromArgb(255, 0xFF, 0x70, 0x70),"), "interdicted orange FF8030, the enemy red FF7070, at full strength (1.0.4)");
        Assert.True(layer.Contains("OurBand = Color.FromArgb(34, 0x7F, 0xB8, 0xFF), EnemyBand = Color.FromArgb(30, 0xFF, 0x70, 0x70),")
                    && layer.Contains("OurBandEdge = Color.FromArgb(90, 0x7F, 0xB8, 0xFF), EnemyBandEdge = Color.FromArgb(80, 0xFF, 0x70, 0x70);"), "the hover bands stay");
        Assert.True(layer.Contains("!ours ? EnemyLane : condition == LaneCondition.Secure ? OurLane : condition == LaneCondition.Contested ? OurContested : OurInterdicted;"),
            "the enemy's one red in every state, ours by state");
        Assert.True(!layer.Contains("0x5F, 0x8A, 0xBF") && !layer.Contains("0xBF, 0x54, 0x54") && !layer.Contains("0xAE, 0x90, 0x3C") && !layer.Contains("0xBF, 0x60, 0x24"), "the faded colours gone");
        // About twice as light as the faded ones (the entry: blue 0.24 to 0.46, red 0.18 to 0.34).
        Assert.True(Math.Abs(Luminance(0x7FB8FF) - 0.46) < 0.01 && Math.Abs(Luminance(0x5F8ABF) - 0.24) < 0.01, $"blue's luminance: {Luminance(0x7FB8FF):0.00}, was {Luminance(0x5F8ABF):0.00}");
        Assert.True(Math.Abs(Luminance(0xFF7070) - 0.34) < 0.01 && Math.Abs(Luminance(0xBF5454) - 0.18) < 0.01, $"red's luminance: {Luminance(0xFF7070):0.00}, was {Luminance(0xBF5454):0.00}");
    }

    // Today's widths and dashes unchanged, and what the colours then give: our secure trunk about 38 % of a solid line's ink (was 29 %), the
    // enemy's trunk about 32 % (was 24 %); every lane of either side carries more ink than before, in the same order (trunk, plain, feeder).
    public static void TheWidthsAndDashesStayAndTheInkRises()
    {
        string lanes = Source("UI", "Map", "GlobeLanes.cs"), lines = Source("UI", "Map", "GlobeLines.cs");
        double ourPx = Number(lanes, "OurPx"), theirPx = Number(lanes, "TheirPx"), feeder = Number(lanes, "FeederShare"), other = Number(lanes, "OtherShare"),
            dash = Number(lanes, "DashPx"), secure = Number(lanes, "SecureGapPx"), contested = Number(lanes, "ContestedGapPx"), interdicted = Number(lanes, "InterdictedGapPx"),
            scale = Number(lines, "WidthScale");
        Assert.True(ourPx == 2.0 && theirPx == 1.6 && feeder == 0.45 && other == 0.7, $"the widths:{ourPx}, {theirPx}, x{feeder}, x{other}");
        Assert.True(dash == 5 && secure == 4 && contested == 8 && interdicted == 16 && scale == 0.57, $"the dashes:{dash} px, gaps {secure}/{contested}/{interdicted}; widths x{scale}");
        Assert.True(lanes.Contains("stroke.A * GlobeLines.ThinAlpha(width)") && lines.Contains("public static float ThinAlpha(double px) => (float)Math.Max(0, Math.Min(1, px * WidthScale));"),
            "(the thinning by alpha, as before)");

        double Thin(double px) => Math.Max(0, Math.Min(1, px * scale));
        double Ink(int alpha, double px, double gap) => alpha / 255.0 * Thin(px) * dash / (dash + gap);
        double[] shares = { 1, other, feeder };
        // Ours: secure, contested, interdicted; then the enemy's (one colour in every state).
        // ((1.0.4) The convoy lanes made more visible on the map, by full colour only: now at full strength;
        // "was" is 1.0.3's (a175 / a185 / a195, the enemy's a160): every lane carries 1.3 to 1.6 times its ink.)
        (int Now, int Was, double Gap)[] ours = { (255, 175, secure), (255, 185, contested), (255, 195, interdicted) };
        (int Now, int Was, double Gap)[] theirs = { (255, 160, secure), (255, 160, contested), (255, 160, interdicted) };
        foreach (var (side, px, states) in new[] { ("ours", ourPx, ours), ("the enemy's", theirPx, theirs) })
            foreach (var (now, was, gap) in states)
            {
                double last = double.MaxValue;
                foreach (double share in shares)
                {
                    double ink = Ink(now, px * share, gap), before = Ink(was, px * share, gap);
                    Assert.True(ink > before * 1.3 && ink < before * 1.6, $"{side}, gap {gap}, x{share}: {ink:P0}, was {before:P0}");
                    Assert.True(ink < last, $"{side}, gap {gap}: trunk over plain over feeder ({ink:P1} after {last:P1})");
                    last = ink;
                }
            }
        double ourTrunk = Ink(255, ourPx, secure), theirTrunk = Ink(255, theirPx, secure), theirFeeder = Ink(255, theirPx * feeder, secure);
        Assert.True(Math.Abs(ourTrunk - 0.56) < 0.01, $"our secure trunk: {ourTrunk:P1} (38 % in 1.0.3)");
        Assert.True(Math.Abs(theirTrunk - 0.51) < 0.01, $"the enemy's trunk: {theirTrunk:P1} (32 % in 1.0.3)");
        Assert.True(theirFeeder > 0.22 && theirTrunk < ourTrunk, $"the enemy's feeder {theirFeeder:P1}; the enemy's still under ours");
    }
}
