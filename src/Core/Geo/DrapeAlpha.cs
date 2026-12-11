using System;

namespace DynamicCampaignMod.Core.Geo
{
    // ((Globe map, package 2) One pixel of the fog's or the land tint's texture, in the form its drawer blends: game-free and tested
    // (DrapeAlphaTests, FrontMapTests). On the globe, UI/Map/GlobeDrape draws both with Unity's Unlit/Transparent (Blend SrcAlpha
    // OneMinusSrcAlpha): it multiplies the colour by the alpha itself, so the pixel must be STRAIGHT (the colour whole, the opacity alone
    // scaled); premultiplied pixels there would be multiplied twice, the land tint at alpha 0.10 losing its colour into a 10% darkening. RGBA
    // bytes packed in a uint, little-endian (R in the low byte): Unity's RGBA32.
    public static class DrapeAlpha
    {
        // A colour at opacity `alpha` (0..1, clamped).
        public static uint Packed(byte r, byte g, byte b, double alpha)
        {
            alpha = Math.Max(0, Math.Min(1, alpha));
            uint a = (uint)Math.Round(255 * alpha);
            return r | (uint)g << 8 | (uint)b << 16 | a << 24;
        }

        public static (byte R, byte G, byte B, byte A) Bytes(uint c) => ((byte)c, (byte)(c >> 8), (byte)(c >> 16), (byte)(c >> 24));
    }
}
