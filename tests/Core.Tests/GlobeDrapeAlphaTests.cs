using System;
using DynamicCampaignMod.Core.Geo;

// ((Globe map, package 2) The fog's and the land tint's pixels (Core/Geo/DrapeAlpha): straight for the globe's drape (Unity's
// Unlit/Transparent multiplies by the alpha itself). ((Globe map, package 5) The premultiplied form went with the flat map.)
internal static class GlobeDrapeAlphaTests
{
    // Straight keeps the colour whole at any opacity and carries the opacity in the alpha; clamped at one.
    public static void StraightKeepsTheColourWhole()
    {
        foreach (var (r, g, b) in new (byte, byte, byte)[] { (8, 14, 26), (0x80, 0xE0, 0xFF), (0xFF, 0x80, 0x80) })
            for (int step = 0; step <= 20; step++)
            {
                double alpha = step / 20.0;
                var s = DrapeAlpha.Bytes(DrapeAlpha.Packed(r, g, b, alpha));
                Assert.True(s.A == (byte)Math.Round(255 * alpha), $"alpha {alpha}: {s.A}");
                Assert.True(s.R == r && s.G == g && s.B == b, $"straight at {alpha}: the colour whole");
            }
        Assert.True(DrapeAlpha.Packed(8, 14, 26, 1.5) == DrapeAlpha.Packed(8, 14, 26, 1), "clamped at one: the colour, opaque");
        Assert.True(DrapeAlpha.Packed(8, 14, 26, -1) >> 24 == 0, "clamped at zero: no opacity");
    }

    // The bytes in Unity's RGBA32 order (R in the low byte).
    public static void PixelsAreUnitysRgba32()
    {
        uint c = DrapeAlpha.Packed(1, 2, 3, 1);
        Assert.True(c == 0xFF030201u, $"{c:x8}");
        Assert.True(DrapeAlpha.Bytes(c) == (1, 2, 3, 255), "and back");
    }
}
