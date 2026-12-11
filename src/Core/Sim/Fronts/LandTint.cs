using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace DynamicCampaignMod.Core.Sim
{
    // (A political-map tint by side, subtle, Civ 6 style: blue-held land a light blue wash, red-held land a
    // light red wash, neutrals untinted; the wash stronger near the edges (country borders and the front) and fading inward, like Civ 6's
    // territory glow; updated when cells change hands; the counters' NATO light blue/light red family; readable over the terrain map and not
    // hiding the fog.) The land war's tint as one picture over the land map's raster window, pure and tested (FrontMapTests); drawn by
    // UI/Map/TintLayer as one texture under the fog (the fog shades over it), painted again only where cells change hands, never per frame.
    // (Always ours light blue, the enemy's light red, whichever side the player is: in Red Tide red's land is blue.)
    // - THE GRID (cost and memory): the raster's 0.05° pixels taken Factor x Factor (the smallest Factor of 2 or more
    //   giving at most MostPixels: 0.1° for Hold the Gap, 0.15° for the Pacific maps), bilinear on the map; each tint pixel its cells' most
    //   common (CellAt).
    // - THE WASH: a cell's pixels in its holder's tint, ours (the viewer's) light blue, the enemy's light red (FrontCounters' APP-6 fills),
    //   at BaseAlpha; no cell (the sea, neutral land): nothing.
    // - THE GLOW: stronger toward the nearest edge within GlowDeg: the country borders (LandBorders' lines, as drawn) and the front
    //   (FrontLines' chains, as drawn), EdgeAlpha at the edge easing to BaseAlpha (the square of the distance's share left): the borders'
    //   distance worked out once, the front's at the build and then (Update) only in a box round each cell that changed hands (its pixels and
    //   the glow's reach about them: the line changes only there), each box repainted and handed to the map as a dirty rectangle (Dirty), so
    //   the map uploads only those.
    // Pixels: RGBA bytes with straight alpha (R, G, B, A in a uint, little-endian: Unity's RGBA32; the globe's drape, Core/Geo/DrapeAlpha),
    // row 0 the south edge (Unity's textures start at the bottom).
    internal sealed class LandTint
    {
        public const int MostPixels = 700_000;
        public const double GlowDeg = 0.3, BaseAlpha = 0.10, EdgeAlpha = 0.34;
        // (FrontLayer's APP-6 fills: friendly "crystal blue", hostile "salmon".)
        public static readonly (byte R, byte G, byte B) Ours = (0x80, 0xE0, 0xFF), Theirs = (0xFF, 0x80, 0x80);
        private const byte Far = 255;

        private readonly LandMap _map;
        private readonly LandFronts _fronts;
        private readonly int _viewer;
        public readonly int Width, Height, Factor;
        // The picture's box in degrees (the campaign's longitudes), and a pixel's size.
        public readonly double West, East, South, North, PixelDeg;
        public readonly uint[] Pixels;
        // Each tint pixel's cell (index + 1, 0 none), 16 bits while the cells fit.
        private readonly ushort[] _cell16;
        private readonly int[] _cell32;
        // Each pixel's distance to the nearest border and to the front, as a share of the glow's reach in 254ths (Far: beyond it).
        private readonly byte[] _borderDist, _frontDist;
        private readonly double _reach;
        // Each cell's holder as last painted, and its pixels' box (x, rows from the north).
        private readonly byte[] _painted;
        private readonly int[] _box;
        // The rectangles repainted by the last Update (x, y from the south, width, height): what the map uploads.
        public readonly List<(int X, int Y, int W, int H)> Dirty = new List<(int, int, int, int)>();
        // (The tests and MapPerf) The build's and last update's time (ms), the pixels repainted by the last update.
        public double BuildMs, UpdateMs;
        public int Repainted;
        // About how much memory it holds (bytes).
        public long Bytes => 4L * Pixels.Length + 2L * _borderDist.Length + (_cell16 != null ? 2L * _cell16.Length : 4L * _cell32.Length) + 17L * _painted.Length;

        public LandTint(LandFronts fronts, string viewer, FrontLines lines = null)
        {
            var timer = Stopwatch.StartNew();
            _fronts = fronts;
            _map = fronts.Map;
            _viewer = fronts.SideIndex(viewer);
            Factor = 2;
            while ((long)((_map.Cols + Factor - 1) / Factor) * ((_map.Rows + Factor - 1) / Factor) > MostPixels)
                Factor++;
            Width = (_map.Cols + Factor - 1) / Factor;
            Height = (_map.Rows + Factor - 1) / Factor;
            PixelDeg = LandMap.PixelDeg * Factor;
            West = _map.Col0 * LandMap.PixelDeg - 180;
            North = 90 - _map.Row0 * LandMap.PixelDeg;
            East = West + Width * PixelDeg;
            South = North - Height * PixelDeg;
            _reach = GlowDeg / PixelDeg;
            int n = Width * Height;
            Pixels = new uint[n];
            _borderDist = new byte[n];
            _frontDist = new byte[n];
            for (int i = 0; i < n; i++)
                _borderDist[i] = _frontDist[i] = Far;
            if (_map.Cells.Count < ushort.MaxValue)
                _cell16 = new ushort[n];
            else
                _cell32 = new int[n];
            var votes = new int[Factor * Factor];
            for (int yn = 0; yn < Height; yn++)
                for (int x = 0; x < Width; x++)
                {
                    int k = 0;
                    for (int dy = 0; dy < Factor; dy++)
                        for (int dx = 0; dx < Factor; dx++)
                            votes[k++] = _map.RasterValue(yn * Factor + dy, x * Factor + dx);
                    int v = Most(votes), i = Index(x, yn);
                    if (_cell16 != null)
                        _cell16[i] = (ushort)v;
                    else
                        _cell32[i] = v;
                }
            _painted = new byte[_map.Cells.Count];
            _box = new int[4 * _map.Cells.Count];
            for (int c = 0; c < _map.Cells.Count; c++)
                (_box[4 * c], _box[4 * c + 1], _box[4 * c + 2], _box[4 * c + 3]) = (int.MaxValue, int.MaxValue, -1, -1);
            for (int yn = 0; yn < Height; yn++)
                for (int x = 0; x < Width; x++)
                {
                    int v = CellAt(x, yn);
                    if (v == 0)
                        continue;
                    int b = 4 * (v - 1);
                    _box[b] = Math.Min(_box[b], x);
                    _box[b + 1] = Math.Min(_box[b + 1], yn);
                    _box[b + 2] = Math.Max(_box[b + 2], x);
                    _box[b + 3] = Math.Max(_box[b + 3], yn);
                }
            var all = (0, 0, Width - 1, Height - 1);
            foreach (LandBorders.Line line in LandBorders.Of(_map).All)
                Stamp(line.Lat, line.Lon, line.Closed, _borderDist, all);
            if (lines != null)
                foreach (FrontLines.Chain chain in lines.Chains)
                    Stamp(chain.Lat, chain.Lon, chain.Closed, _frontDist, all);
            for (int c = 0; c < _painted.Length; c++)
                _painted[c] = fronts.Owner[c];
            for (int i = 0; i < n; i++)
                Pixels[i] = Colour(i);
            BuildMs = timer.Elapsed.TotalMilliseconds;
        }

        // (`yn`: rows from the north, as the raster's.) The pixel's index in Pixels (rows from the south).
        private int Index(int x, int yn) => (Height - 1 - yn) * Width + x;

        private int CellAt(int x, int yn) => _cell16 != null ? _cell16[Index(x, yn)] : _cell32[Index(x, yn)];

        private static int Most(int[] votes)
        {
            int best = 0, bestCount = 0;
            for (int i = 0; i < votes.Length; i++)
            {
                if (votes[i] == 0)
                    continue;
                int count = 0;
                for (int j = 0; j < votes.Length; j++)
                    if (votes[j] == votes[i])
                        count++;
                if (count > bestCount)
                    (best, bestCount) = (votes[i], count);
            }
            return best;
        }

        // The front now (`lines`, as the map draws it): each cell that changed hands since the last paint, its box and the glow's reach about
        // it repainted (the front's glow worked out again there only), listed in Dirty. True if any pixel changed.
        public bool Update(FrontLines lines)
        {
            var timer = Stopwatch.StartNew();
            Dirty.Clear();
            Repainted = 0;
            int reach = (int)Math.Ceiling(_reach) + 1;
            var boxes = new List<(int X0, int Y0, int X1, int Y1)>();
            for (int c = 0; c < _painted.Length; c++)
            {
                if (_painted[c] == _fronts.Owner[c])
                    continue;
                _painted[c] = _fronts.Owner[c];
                int b = 4 * c;
                if (_box[b + 2] < 0)
                    continue;
                var box = (X0: Math.Max(0, _box[b] - reach), Y0: Math.Max(0, _box[b + 1] - reach), X1: Math.Min(Width - 1, _box[b + 2] + reach),
                           Y1: Math.Min(Height - 1, _box[b + 3] + reach));
                // (Boxes that touch made one: a front moving a few cells is one rectangle.)
                for (int k = boxes.Count - 1; k >= 0; k--)
                {
                    var o = boxes[k];
                    if (o.X0 <= box.X1 + 1 && box.X0 <= o.X1 + 1 && o.Y0 <= box.Y1 + 1 && box.Y0 <= o.Y1 + 1)
                    {
                        box = (Math.Min(o.X0, box.X0), Math.Min(o.Y0, box.Y0), Math.Max(o.X1, box.X1), Math.Max(o.Y1, box.Y1));
                        boxes.RemoveAt(k);
                    }
                }
                boxes.Add(box);
            }
            bool changed = false;
            foreach (var (x0, y0, x1, y1) in boxes)
            {
                for (int yn = y0; yn <= y1; yn++)
                    for (int x = x0; x <= x1; x++)
                        _frontDist[Index(x, yn)] = Far;
                if (lines != null)
                    foreach (FrontLines.Chain chain in lines.Chains)
                        Stamp(chain.Lat, chain.Lon, chain.Closed, _frontDist, (x0, y0, x1, y1));
                for (int yn = y0; yn <= y1; yn++)
                    for (int x = x0; x <= x1; x++)
                    {
                        int i = Index(x, yn);
                        uint colour = Colour(i);
                        if (Pixels[i] != colour)
                        {
                            Pixels[i] = colour;
                            changed = true;
                        }
                    }
                Repainted += (x1 - x0 + 1) * (y1 - y0 + 1);
                Dirty.Add((x0, Height - 1 - y1, x1 - x0 + 1, y1 - y0 + 1));
            }
            UpdateMs = timer.Elapsed.TotalMilliseconds;
            return changed;
        }

        // A pixel's colour now (see the class).
        private uint Colour(int i)
        {
            int x = i % Width, yn = Height - 1 - i / Width;
            int v = CellAt(x, yn);
            if (v == 0)
                return 0;
            byte owner = _fronts.Owner[v - 1];
            if (owner == LandFronts.None)
                return 0;
            double share = Math.Min(_borderDist[i], _frontDist[i]) / 254.0;
            var c = owner == _viewer ? Ours : Theirs;
            return DynamicCampaignMod.Core.Geo.DrapeAlpha.Packed(c.R, c.G, c.B, AlphaAt(share));
        }

        // The wash's opacity at a share of the glow's reach from the nearest edge (0 at it, 1 or more beyond).
        public static double AlphaAt(double share) => share >= 1 ? BaseAlpha : BaseAlpha + (EdgeAlpha - BaseAlpha) * (1 - share) * (1 - share);

        // The pixels of `clip` (x0, yn0, x1, yn1) within the glow's reach of a line (degrees) given their distance, the nearest kept.
        private void Stamp(double[] lat, double[] lon, bool closed, byte[] dist, (int X0, int Y0, int X1, int Y1) clip)
        {
            int n = lat.Length, segments = closed ? n : n - 1;
            int reach = (int)Math.Ceiling(_reach);
            for (int s = 0; s < segments; s++)
            {
                int t = (s + 1) % n;
                double ax = (lon[s] - West) / PixelDeg, ay = (North - lat[s]) / PixelDeg, bx = (lon[t] - West) / PixelDeg, by = (North - lat[t]) / PixelDeg;
                int x0 = Math.Max(clip.X0, (int)Math.Floor(Math.Min(ax, bx)) - reach), x1 = Math.Min(clip.X1, (int)Math.Ceiling(Math.Max(ax, bx)) + reach);
                int y0 = Math.Max(clip.Y0, (int)Math.Floor(Math.Min(ay, by)) - reach), y1 = Math.Min(clip.Y1, (int)Math.Ceiling(Math.Max(ay, by)) + reach);
                if (x0 > x1 || y0 > y1)
                    continue;
                double dx = bx - ax, dy = by - ay, length2 = dx * dx + dy * dy;
                for (int yn = y0; yn <= y1; yn++)
                    for (int x = x0; x <= x1; x++)
                    {
                        // (From the pixel's centre.)
                        double px = x + 0.5 - ax, py = yn + 0.5 - ay;
                        double k = length2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, (px * dx + py * dy) / length2));
                        double ex = px - k * dx, ey = py - k * dy, d = Math.Sqrt(ex * ex + ey * ey) / _reach;
                        if (d >= 1)
                            continue;
                        int i = Index(x, yn);
                        byte q = (byte)Math.Min(254, (int)(d * 254));
                        if (q < dist[i])
                            dist[i] = q;
                    }
            }
        }
    }
}
