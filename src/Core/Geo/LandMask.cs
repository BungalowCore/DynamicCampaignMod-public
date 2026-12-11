using System;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.Geo
{
    // (Rework O2: land between a ship's or base's sensor and its target blocks its radar and ESM; airborne sensors look over
    // land) The campaign map's land for the sensors' line of sight: the heightmap's pixels (0.05 deg, about 3 nm) over the theatre as a bitset
    // (a pixel land when its centre's height is 0 m or more, Heightmap.At), and a coarse raster of Block x Block pixels (0.8 deg) marked "near
    // land" when it or one of its eight neighbours holds a land pixel. Made once a campaign as it loads (CampaignSim's constructor: NavGrid.Land),
    // never read again.
    // Between(a, b, leadA, leadB), the line of sight between two points (straight in latitude and longitude, as the map draws a leg):
    // - (the date line) `b` taken to the side of `a` (GeoPoint.TurnNearest), and both into the mask's longitudes by the same turns:
    //   Midway (177.4 W, or 182.6 E in a theatre running past 180) and Oahu read alike whichever way either is written;
    // - first the coarse raster, sampled every half block: a line whose every sample lies in a block not near land has no land within a block
    //   of it (the dilation covers what falls between samples): clear, the usual case of open sea, in a handful of look-ups;
    // - else an integer pixel walk (Amanatides-Woo: the pixels the line crosses, each once), stopping at the first land pixel that blocks;
    // - an end's own coast is not its obstacle: the run of land pixels the line starts in is skipped up to that end's lead (a
    //   base's BaseLeadNm, an airfield a few miles inland or a port's quays; a ship at sea's ShipLeadNm, at most its own pixel or two; a group
    //   in port is no sensor at all, off the map), the far end's found by a short walk back from it first. Land beyond those runs blocks.
    //   A lead counts the walk's steps, each a pixel's edge crossed (Manhattan steps of about 3 nm): along a diagonal it
    //   reaches a little less far.
    // No allocation: the walks are a struct's.
    internal sealed class LandMask
    {
        public const int Block = 16;
        // How far an end's own land is skipped: a base's (an inland airfield, a port's quays) and a ship's at sea.
        public const double BaseLeadNm = 30, ShipLeadNm = 6;
        private const double PixelDeg = Heightmap.PixelDeg;
        // (About a pixel's edge north-south, nm: a lead's steps.)
        private const double StepNm = PixelDeg * 60;

        private readonly double _lat0, _lon0;
        private readonly int _cols, _rows, _bcols, _brows;
        private readonly ulong[] _bits;
        private readonly bool[] _near;

        public LandMask(Heightmap heights, GeoBounds bounds)
        {
            _lat0 = bounds.latMin;
            _lon0 = bounds.lonMin;
            _cols = Math.Max(1, (int)Math.Ceiling((bounds.lonMax - bounds.lonMin) / PixelDeg));
            _rows = Math.Max(1, (int)Math.Ceiling((bounds.latMax - bounds.latMin) / PixelDeg));
            _bits = new ulong[(_cols * _rows + 63) / 64];
            _bcols = (_cols + Block - 1) / Block;
            _brows = (_rows + Block - 1) / Block;
            var land = new bool[_bcols * _brows];
            for (int r = 0; r < _rows; r++)
                for (int c = 0; c < _cols; c++)
                    if (heights.At(_lat0 + (r + 0.5) * PixelDeg, _lon0 + (c + 0.5) * PixelDeg) >= 0)
                    {
                        int i = r * _cols + c;
                        _bits[i >> 6] |= 1UL << (i & 63);
                        land[r / Block * _bcols + c / Block] = true;
                    }
            _near = new bool[land.Length];
            for (int r = 0; r < _brows; r++)
                for (int c = 0; c < _bcols; c++)
                {
                    bool near = false;
                    for (int dr = -1; dr <= 1 && !near; dr++)
                        for (int dc = -1; dc <= 1 && !near; dc++)
                        {
                            int rr = r + dr, cc = c + dc;
                            near = rr >= 0 && cc >= 0 && rr < _brows && cc < _bcols && land[rr * _bcols + cc];
                        }
                    _near[r * _bcols + c] = near;
                }
        }

        // A pixel is land (outside the theatre: sea, as the map shows nothing there).
        private bool Land(int c, int r)
        {
            if (c < 0 || r < 0 || c >= _cols || r >= _rows)
                return false;
            int i = r * _cols + c;
            return (_bits[i >> 6] >> (i & 63) & 1UL) != 0;
        }

        private bool Near(double x, double y)
        {
            int c = (int)Math.Floor(x / Block), r = (int)Math.Floor(y / Block);
            return c >= 0 && r >= 0 && c < _bcols && r < _brows && _near[r * _bcols + c];
        }

        // A longitude into the mask's (lon0 to lon0 + 360).
        private double Lon(double lon) => lon - 360 * Math.Floor((lon - _lon0) / 360);

        public bool IsLand(GeoPoint p) => Land((int)Math.Floor((Lon(p.Lon) - _lon0) / PixelDeg), (int)Math.Floor((p.Lat - _lat0) / PixelDeg));

        // Whether land stands between `a` and `b` (see above), `leadA` and `leadB` nm of each end's own coast skipped.
        public bool Between(GeoPoint a, GeoPoint b, double leadA = ShipLeadNm, double leadB = ShipLeadNm)
        {
            double aLon = Lon(a.Lon), bLon = b.Lon + 360 * GeoPoint.TurnNearest(b.Lon, aLon);
            double x0 = (aLon - _lon0) / PixelDeg, y0 = (a.Lat - _lat0) / PixelDeg, x1 = (bLon - _lon0) / PixelDeg, y1 = (b.Lat - _lat0) / PixelDeg;
            int samples = Math.Max(1, (int)Math.Ceiling(Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0)) / (Block / 2.0)));
            bool near = false;
            for (int i = 0; i <= samples && !near; i++)
                near = Near(x0 + (x1 - x0) * i / samples, y0 + (y1 - y0) * i / samples);
            if (!near)
                return false;
            int stepsA = Steps(leadA), stepsB = Steps(leadB);
            // The far end's own coast: how many steps back from `b` its run of land goes (0: `b` on water), up to its lead.
            var back = new Walk(x1, y1, x0, y0);
            int total = back.Left + 1, farRun = 0;
            while (farRun < stepsB && Land(back.X, back.Y) && back.Next())
                farRun++;
            int lastOpen = total - 1 - farRun;
            var walk = new Walk(x0, y0, x1, y1);
            bool leading = true;
            for (int i = 0; ; i++)
            {
                if (i >= lastOpen)
                    return false;
                bool land = Land(walk.X, walk.Y);
                if (leading)
                {
                    if (!land)
                        leading = false;
                    else if (i >= stepsA)
                        return true;
                }
                else if (land)
                    return true;
                if (!walk.Next())
                    return false;
            }
        }

        // A lead in the walk's steps: its own pixel and as many more as fit (none: its own pixel only).
        private static int Steps(double leadNm) => 1 + Math.Max(0, (int)Math.Floor(leadNm / StepNm));

        // The pixels a line crosses, from its start's to its end's, each once (Amanatides-Woo).
        private struct Walk
        {
            public int X, Y, Left;
            private readonly int _stepX, _stepY;
            private double _nextX, _nextY;
            private readonly double _alongX, _alongY;

            public Walk(double x0, double y0, double x1, double y1)
            {
                X = (int)Math.Floor(x0);
                Y = (int)Math.Floor(y0);
                int xEnd = (int)Math.Floor(x1), yEnd = (int)Math.Floor(y1);
                Left = Math.Abs(xEnd - X) + Math.Abs(yEnd - Y);
                _stepX = Math.Sign(x1 - x0);
                _stepY = Math.Sign(y1 - y0);
                double dx = Math.Abs(x1 - x0), dy = Math.Abs(y1 - y0);
                _alongX = dx > 0 ? 1 / dx : double.MaxValue;
                _alongY = dy > 0 ? 1 / dy : double.MaxValue;
                _nextX = _stepX == 0 ? double.MaxValue : (_stepX > 0 ? X + 1 - x0 : x0 - X) * _alongX;
                _nextY = _stepY == 0 ? double.MaxValue : (_stepY > 0 ? Y + 1 - y0 : y0 - Y) * _alongY;
            }

            public bool Next()
            {
                if (Left <= 0)
                    return false;
                if (_nextX < _nextY)
                {
                    X += _stepX;
                    _nextX += _alongX;
                }
                else
                {
                    Y += _stepY;
                    _nextY += _alongY;
                }
                Left--;
                return true;
            }
        }
    }
}
