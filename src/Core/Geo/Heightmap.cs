using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Geo
{
    // Window of the game's world elevation map, terrain/data/lowres.raw: 7200 x 3600 signed 16-bit
    // metres, 0.05 degrees per pixel, row 0 at 90N, column 0 at 180W. The sea is below 0.
    // (Checked against Mount Fuji ~1670 m, Sea of Japan ~-1480 m, Mariana Trench ~-9990 m.)
    // Which file to read is the game adapter's business (GameFiles.HeightmapPath).
    internal sealed class Heightmap
    {
        public const double PixelDeg = 0.05;
        private const int Width = 7200, Height = 3600;

        private readonly short[] _heights;
        private readonly int _col0, _row0, _cols, _rows;

        private Heightmap(short[] heights, int col0, int row0, int cols, int rows)
        {
            _heights = heights;
            _col0 = col0;
            _row0 = row0;
            _cols = cols;
            _rows = rows;
        }

        // Only the rows and columns covering the bounds (plus a margin) are read. Columns are counted on from 180W,
        // past 180E when the theatre crosses the date line (its longitudes run on past 180): the file wraps round.
        public static Heightmap Load(GeoBounds bounds, string path)
        {
            int col0 = (int)Math.Floor((bounds.lonMin + 180) / PixelDeg) - 2;
            int col1 = (int)Math.Ceiling((bounds.lonMax + 180) / PixelDeg) + 2;
            int row0 = Math.Max(0, (int)Math.Floor((90 - bounds.latMax) / PixelDeg) - 2);
            int row1 = Math.Min(Height - 1, (int)Math.Ceiling((90 - bounds.latMin) / PixelDeg) + 2);
            int cols = Math.Min(Width, col1 - col0 + 1), rows = row1 - row0 + 1;

            var heights = new short[cols * rows];
            var buffer = new byte[cols * 2];
            using (var file = File.OpenRead(path))
            {
                for (int r = 0; r < rows; r++)
                {
                    // One read, or two where the window crosses the file's edge at 180.
                    for (int c = 0; c < cols;)
                    {
                        int fileCol = ((col0 + c) % Width + Width) % Width;
                        int run = Math.Min(cols - c, Width - fileCol);
                        file.Position = 2L * ((long)(row0 + r) * Width + fileCol);
                        int read = 0;
                        while (read < run * 2)
                        {
                            int n = file.Read(buffer, read, run * 2 - read);
                            if (n <= 0)
                                throw new EndOfStreamException("lowres.raw is shorter than expected.");
                            read += n;
                        }
                        Buffer.BlockCopy(buffer, 0, heights, (r * cols + c) * 2, run * 2);
                        c += run;
                    }
                }
            }
            return new Heightmap(heights, col0, row0, cols, rows);
        }

        // A made-up map over `bounds` (for tests: 0.22, NavGridTests' basins): `height` gives each pixel's elevation from its
        // centre's latitude and longitude.
        public static Heightmap Made(GeoBounds bounds, Func<double, double, short> height)
        {
            int col0 = (int)Math.Floor((bounds.lonMin + 180) / PixelDeg) - 2;
            int col1 = (int)Math.Ceiling((bounds.lonMax + 180) / PixelDeg) + 2;
            int row0 = Math.Max(0, (int)Math.Floor((90 - bounds.latMax) / PixelDeg) - 2);
            int row1 = Math.Min(Height - 1, (int)Math.Ceiling((90 - bounds.latMin) / PixelDeg) + 2);
            int cols = col1 - col0 + 1, rows = row1 - row0 + 1;
            var heights = new short[cols * rows];
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    heights[r * cols + c] = height(90 - (row0 + r + 0.5) * PixelDeg, (col0 + c + 0.5) * PixelDeg - 180);
            return new Heightmap(heights, col0, row0, cols, rows);
        }

        // (Atlantic 1972) A campaign's straits (campaign.json "straits": the Bosporus, the Dardanelles, a few hundred metres to a km
        // wide, land at 0.05°) made water down their lines: every pixel within half a pixel of the line, so a band two pixels wide and
        // every 0.1° cell of the routes' grid it crosses sea (NavGrid: two of its four pixels), ChannelDepthM deep. Deeper water
        // already there is kept. Returns the map, carved.
        public const short ChannelDepthM = -40;

        public Heightmap Carve(IEnumerable<StraitDefinition> straits)
        {
            const double step = PixelDeg / 4, half = PixelDeg / 2;
            foreach (StraitDefinition strait in straits ?? Enumerable.Empty<StraitDefinition>())
                for (int i = 1; i < strait.points.Count; i++)
                {
                    double[] a = strait.points[i - 1], b = strait.points[i];
                    int n = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(b[0] - a[0]), Math.Abs(b[1] - a[1])) / step));
                    for (int k = 0; k <= n; k++)
                    {
                        double lat = a[0] + (b[0] - a[0]) * k / n, lon = a[1] + (b[1] - a[1]) * k / n;
                        foreach (double dLat in new[] { -half, half })
                            foreach (double dLon in new[] { -half, half })
                                Deepen(lat + dLat, lon + dLon);
                    }
                }
            return this;
        }

        private void Deepen(double lat, double lon)
        {
            int col = (int)Math.Floor((lon + 180) / PixelDeg) - _col0;
            int row = (int)Math.Floor((90 - lat) / PixelDeg) - _row0;
            if (col < 0)
                col += Width;
            else if (col >= _cols)
                col -= Width;
            if (col >= 0 && row >= 0 && col < _cols && row < _rows)
                _heights[row * _cols + col] = Math.Min(_heights[row * _cols + col], ChannelDepthM);
        }

        // Elevation in metres; outside the loaded window counts as land. A longitude a turn off the theatre's
        // count (-158 for 202) is found too.
        public int At(double lat, double lon)
        {
            int col = (int)Math.Floor((lon + 180) / PixelDeg) - _col0;
            int row = (int)Math.Floor((90 - lat) / PixelDeg) - _row0;
            if (col < 0)
                col += Width;
            else if (col >= _cols)
                col -= Width;
            if (col < 0 || row < 0 || col >= _cols || row >= _rows)
                return 1;
            return _heights[row * _cols + col];
        }

        // ((1.0.1 sat-globe) The whole world's land and sea, coarse: every `step`th pixel of every `step`th row (8: 0.4°, 900 x 450), read once,
        // a row at a time; for the INTELLIGENCE window's globe beyond the theatre (Load reads only the theatre's window).
        public static WorldMask World(string path, int step = 8)
        {
            int cols = Width / step, rows = Height / step;
            var land = new bool[cols * rows];
            var buffer = new byte[Width * 2];
            using (var file = File.OpenRead(path))
                for (int r = 0; r < rows; r++)
                {
                    file.Position = 2L * (r * step + step / 2) * Width;
                    int read = 0;
                    while (read < buffer.Length)
                    {
                        int n = file.Read(buffer, read, buffer.Length - read);
                        if (n <= 0)
                            throw new EndOfStreamException("lowres.raw is shorter than expected.");
                        read += n;
                    }
                    for (int c = 0; c < cols; c++)
                    {
                        int at = 2 * (c * step + step / 2);
                        land[r * cols + c] = (short)(buffer[at] | buffer[at + 1] << 8) >= 0;
                    }
                }
            return new WorldMask(land, cols, rows, PixelDeg * step);
        }
    }

    // ((1.0.1 sat-globe) The world's land (true) or sea, a cell every `Deg` degrees from 90N and 180W (Heightmap.World, or a test's own).
    internal sealed class WorldMask
    {
        private readonly bool[] _land;
        private readonly int _cols, _rows;
        public readonly double Deg;

        public WorldMask(bool[] land, int cols, int rows, double deg)
        {
            _land = land;
            _cols = cols;
            _rows = rows;
            Deg = deg;
        }

        public bool Land(double lat, double lon)
        {
            int row = (int)((90 - lat) / Deg), col = (int)(((lon + 180) % 360 + 360) % 360 / Deg);
            return _land[Math.Max(0, Math.Min(_rows - 1, row)) * _cols + Math.Max(0, Math.Min(_cols - 1, col))];
        }
    }
}
