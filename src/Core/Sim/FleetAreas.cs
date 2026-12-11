using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Coloured sectors by fleet on the map, with a big name of the fleet on the map, as a
    // toggle in the map filters.) Our side's fleets' sea washed each in its own colour, and each fleet's name
    // over its widest open sea (UI/Map/SectorLayer draws them: one texture, a few labels, the LAYERS toggle "Fleet areas"):
    // - the colours, by the fleet's place in the sectors' order (campaign.json's sectors, the command side's): teal, gold, violet, green, rose,
    //   olive, then again; never the sides' blue nor red. Each is a hue at the game's sea lightness laid over the sea at its Strength (a warm hue
    //   over the blue-grey sea greys out: gold stronger);
    // - Pixels: the sector map's raster as RGBA with straight alpha (Unity's RGBA32 in a uint, little-endian), row 0 the south edge, its sea
    //   pixels in their fleet's colour, land clear. Made when asked (the layer makes its texture once from it), not kept;
    // - NamePoints: each fleet's sea pixel farthest from land and from the other fleets' sea (a 4-neighbour distance over the raster), its
    //   centre; ties to the first found (north-west first).
    internal static class FleetAreas
    {
        private static readonly double[] Hues = { 178, 44, 268, 105, 318, 72 };
        private static readonly double[] Strengths = { 0.34, 0.62, 0.30, 0.34, 0.36, 0.50 };

        // The fleets of the map's sectors, in the order they first come (their colour's index).
        public static List<string> Fleets(CampaignDefinition definition, SectorMap map) =>
            map.SectorIds.Select(id => definition.sectors.FirstOrDefault(s => s.id == id)?.fleet).Where(f => f != null).Distinct().ToList();

        // A fleet's wash (r, g, b at full strength, 0-255) and the alpha it is laid at.
        public static (byte R, byte G, byte B, byte A) Wash(int fleet)
        {
            var (r, g, b) = Hsl(Hues[fleet % Hues.Length], 0.5, 0.6);
            return (r, g, b, (byte)Math.Round(255 * Strengths[fleet % Strengths.Length]));
        }

        // Its name's colour: a light shade of its hue.
        public static (byte R, byte G, byte B) NameColour(int fleet) => Hsl(Hues[fleet % Hues.Length], 0.55, 0.86);

        // (Made each time asked, not kept: the texture is made once from it and the picture let go, some 5 MB for a Pacific campaign.)
        // ((Globe map, package 4: the fleet areas a painted wash, as before) The pixels STRAIGHT, for the globe's
        // drape, which blends by the alpha itself (Core/Geo/DrapeAlpha).)
        public static uint[] Pixels(CampaignDefinition definition, SectorMap map) => Build(definition, map, names: false).Pixels;

        // (Kept with the sector map: a few points.)
        public static Dictionary<string, GeoPoint> NamePoints(CampaignDefinition definition, SectorMap map) => Cache.GetValue(map, m => Build(definition, m, names: true)).Names;

        // The texture's edges, in degrees (the theatre's continuous longitudes).
        public static (double South, double North, double West, double East) Bounds(SectorMap map)
        {
            double north = 90 - map.Row0 * SectorMap.PixelDeg, west = map.Col0 * SectorMap.PixelDeg - 180;
            return (north - map.Rows * SectorMap.PixelDeg, north, west, west + map.Cols * SectorMap.PixelDeg);
        }

        private sealed class Built
        {
            public uint[] Pixels;
            public Dictionary<string, GeoPoint> Names;
        }

        private static readonly ConditionalWeakTable<SectorMap, Built> Cache = new ConditionalWeakTable<SectorMap, Built>();

        private static Built Build(CampaignDefinition definition, SectorMap map, bool names)
        {
            List<string> fleets = Fleets(definition, map);
            int cols = map.Cols, rows = map.Rows;
            int[] fleetOfSector = map.SectorIds.Select(id => fleets.IndexOf(definition.sectors.FirstOrDefault(s => s.id == id)?.fleet)).ToArray();
            uint[] washes = Enumerable.Range(0, fleets.Count).Select(f =>
            {
                var (r, g, b, a) = Wash(f);
                return DrapeAlpha.Packed(r, g, b, a / 255.0);
            }).ToArray();
            var fleetAt = new int[cols * rows];
            var pixels = new uint[cols * rows];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    byte v = map.Raster[r * cols + c];
                    int s = SectorMap.SectorOf(v), f = SectorMap.IsSea(v) && s >= 0 && s < fleetOfSector.Length ? fleetOfSector[s] : -1;
                    fleetAt[r * cols + c] = f;
                    if (f >= 0)
                        pixels[(rows - 1 - r) * cols + c] = washes[f];
                }
            // ((Package 4) Straight pixels: each clear pixel next to a fleet's takes that fleet's colour at alpha 0 (one
            // pixel's dilation), so the drape's bilinear filtering fades the wash into the land instead of into black (a dark rim). Only clear
            // pixels are written and only from washed ones (alpha > 0), so it never spreads further.)
            for (int i = 0; i < pixels.Length; i++)
            {
                if (pixels[i] != 0)
                    continue;
                int c = i % cols;
                uint near = c > 0 && pixels[i - 1] >> 24 != 0 ? pixels[i - 1]
                    : c < cols - 1 && pixels[i + 1] >> 24 != 0 ? pixels[i + 1]
                    : i >= cols && pixels[i - cols] >> 24 != 0 ? pixels[i - cols]
                    : i + cols < pixels.Length && pixels[i + cols] >> 24 != 0 ? pixels[i + cols] : 0;
                pixels[i] = near & 0x00FFFFFF;
            }
            return names ? new Built { Names = Names(map, fleets, fleetAt) } : new Built { Pixels = pixels };
        }

        // Each fleet's name point: the BFS distance from every pixel that isn't its fleet's sea (and the window's edge), its largest.
        private static Dictionary<string, GeoPoint> Names(SectorMap map, List<string> fleets, int[] fleetAt)
        {
            int cols = map.Cols, rows = map.Rows, size = cols * rows;
            var dist = new int[size];
            var queue = new Queue<int>();
            for (int i = 0; i < size; i++)
            {
                int r = i / cols, c = i % cols;
                bool edge = fleetAt[i] < 0 || r == 0 || c == 0 || r == rows - 1 || c == cols - 1
                            || fleetAt[i - 1] != fleetAt[i] || fleetAt[i + 1] != fleetAt[i] || fleetAt[i - cols] != fleetAt[i] || fleetAt[i + cols] != fleetAt[i];
                dist[i] = edge ? 0 : int.MaxValue;
                if (edge)
                    queue.Enqueue(i);
            }
            while (queue.Count > 0)
            {
                int i = queue.Dequeue(), c = i % cols, next = dist[i] + 1;
                if (c > 0 && dist[i - 1] > next) { dist[i - 1] = next; queue.Enqueue(i - 1); }
                if (c < cols - 1 && dist[i + 1] > next) { dist[i + 1] = next; queue.Enqueue(i + 1); }
                if (i >= cols && dist[i - cols] > next) { dist[i - cols] = next; queue.Enqueue(i - cols); }
                if (i + cols < size && dist[i + cols] > next) { dist[i + cols] = next; queue.Enqueue(i + cols); }
            }
            var best = new int[fleets.Count];
            for (int f = 0; f < best.Length; f++)
                best[f] = -1;
            for (int i = 0; i < size; i++)
            {
                int f = fleetAt[i];
                if (f >= 0 && (best[f] < 0 || dist[i] > dist[best[f]]))
                    best[f] = i;
            }
            var names = new Dictionary<string, GeoPoint>();
            for (int f = 0; f < fleets.Count; f++)
                if (best[f] >= 0)
                    names[fleets[f]] = map.Centre(best[f] / cols, best[f] % cols);
            return names;
        }

        private static (byte, byte, byte) Hsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
            var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
            byte B(double v) => (byte)Math.Round(Math.Max(0, Math.Min(1, v + m)) * 255);
            return (B(r), B(g), B(b));
        }
    }
}
