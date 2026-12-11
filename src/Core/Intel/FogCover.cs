using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.Intel
{
    // (Audit M06) The fog of war's cover, pixel by pixel (1 clear, 0 fogged): what UI/Map/FogLayer colours and puts on the map (see
    // there for the rules: our sensors' circles, our home's land, the land war's cells by FrontFog.Sight). Pure, so the partial redraw is
    // tested against a whole one (FrontMapTests.TheFogsPartialRedrawIsAWholeOne).
    // Each pixel's cover depends only on its own place, its cell's sight and the recce over it, so only a box is worked out again: round the
    // sensors that changed (each one's circles where it was and where it is), the recce that changed (likewise: the recce is the same flights
    // and task forces at sea as the sensors, so it moves with them) and the pixels of each cell whose sight changed (FrontFog.Sight worked out
    // again into a second buffer and compared cell by cell). The same values as a whole redraw. The whole picture only on the first draw, a
    // cell changing hands (LandFronts.OwnerVersion) or a box of half the picture or more. Row 0 is the south edge (Unity's textures start at
    // the bottom).
    internal sealed class FogCover
    {
        // A circle's soft edge: the last share of its radius fades out.
        public const double EdgeShare = 0.15;

        public readonly int Width, Height;
        public readonly float[] Cover;
        // The box last worked out (inclusive; X1 < X0 none).
        public int X0, Y0, X1, Y1;
        public bool Whole;

        private readonly double _south, _west, _cellDeg;
        // Our home countries' land (always clear); with the land war on, each pixel's most common cell, its share in cells and its share of
        // land in no cell (FrontFog.Shares).
        private readonly float[] _home;
        private readonly int[] _cellOf;
        private readonly float[] _cellShare, _freeLand, _recceCover;
        // Each cell's pixels' box (the pixels whose most common cell it is; X1 < X0 none), made once.
        private readonly int[] _cellX0, _cellY0, _cellX1, _cellY1;
        // The land's sight as last worked out (FrontFog.Sight into its buffers), the spare buffers the next one goes into, and the holders'
        // version it was worked out with.
        private FrontFog.Buffers _sightBuffers = new FrontFog.Buffers(), _spareBuffers = new FrontFog.Buffers();
        private byte[] _sight;
        private long _ownerVersion;
        // The sensors as last drawn, exactly (position, air range, sea range: the surface's or the submarines', the larger), and how many of
        // each; the recce likewise (position and range, the range in both of the key's last two).
        private readonly Dictionary<(double Lat, double Lon, double Air, double Sea), int> _drawn = new Dictionary<(double, double, double, double), int>();
        private readonly Dictionary<(double Lat, double Lon, double Air, double Sea), int> _recceDrawn = new Dictionary<(double, double, double, double), int>();
        private bool _ready;

        public FogCover(double south, double west, int width, int height, double cellDeg, float[] home,
                        int[] cellOf = null, float[] cellShare = null, float[] freeLand = null)
        {
            (_south, _west, Width, Height, _cellDeg, _home) = (south, west, width, height, cellDeg, home);
            (_cellOf, _cellShare, _freeLand) = (cellOf, cellShare, freeLand);
            Cover = new float[width * height];
            if (cellOf == null)
                return;
            _recceCover = new float[width * height];
            int cells = 0;
            for (int i = 0; i < cellOf.Length; i++)
                cells = Math.Max(cells, cellOf[i] + 1);
            (_cellX0, _cellY0, _cellX1, _cellY1) = (new int[cells], new int[cells], new int[cells], new int[cells]);
            for (int c = 0; c < cells; c++)
                (_cellX0[c], _cellY0[c], _cellX1[c], _cellY1[c]) = (width, height, -1, -1);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int c = cellOf[y * width + x];
                    if (c < 0)
                        continue;
                    (_cellX0[c], _cellY0[c]) = (Math.Min(_cellX0[c], x), Math.Min(_cellY0[c], y));
                    (_cellX1[c], _cellY1[c]) = (Math.Max(_cellX1[c], x), Math.Max(_cellY1[c], y));
                }
        }

        // With the land war's cells (the recce and the cells' holders count).
        public bool HasLand => _cellOf != null;

        // Works the cover out again where it changed; false when nothing did. `fronts`, `viewer` and `recce` only with the land war (HasLand).
        public bool Update(IReadOnlyList<(GeoPoint Position, SensorProfile Sensors)> sensors, LandFronts fronts, string viewer,
                           IReadOnlyList<(GeoPoint At, double Nm)> recce)
        {
            bool land = _cellOf != null;
            int recceCount = land && recce != null ? recce.Count : 0;
            bool whole = !_ready || land && fronts.OwnerVersion != _ownerVersion;
            bool recceChanged = false;
            int x0 = Width, y0 = Height, x1 = -1, y1 = -1;
            if (!whole)
            {
                // (Those drawn and still there, one for one; the rest, gone or new, mark their circles. The recce likewise.)
                for (int k = 0; k < sensors.Count; k++)
                {
                    var key = Key(sensors[k].Position, sensors[k].Sensors);
                    if (_drawn.TryGetValue(key, out int count) && count > 0)
                        _drawn[key] = count - 1;
                    else
                        Grow(key, ref x0, ref y0, ref x1, ref y1);
                }
                foreach (var pair in _drawn)
                    if (pair.Value > 0)
                        Grow(pair.Key, ref x0, ref y0, ref x1, ref y1);
                for (int k = 0; k < recceCount; k++)
                {
                    var key = RecceKey(recce[k]);
                    if (_recceDrawn.TryGetValue(key, out int count) && count > 0)
                        _recceDrawn[key] = count - 1;
                    else
                    {
                        recceChanged = true;
                        Grow(recce[k].At, recce[k].Nm, ref x0, ref y0, ref x1, ref y1);
                    }
                }
                foreach (var pair in _recceDrawn)
                    if (pair.Value > 0)
                    {
                        recceChanged = true;
                        Grow(new GeoPoint(pair.Key.Lat, pair.Key.Lon), pair.Key.Air, ref x0, ref y0, ref x1, ref y1);
                    }
            }
            _drawn.Clear();
            for (int k = 0; k < sensors.Count; k++)
            {
                var key = Key(sensors[k].Position, sensors[k].Sensors);
                _drawn[key] = _drawn.TryGetValue(key, out int count) ? count + 1 : 1;
            }
            _recceDrawn.Clear();
            for (int k = 0; k < recceCount; k++)
            {
                var key = RecceKey(recce[k]);
                _recceDrawn[key] = _recceDrawn.TryGetValue(key, out int count) ? count + 1 : 1;
            }
            _ready = true;
            // (The land's sight depends only on the holders and the recce: worked out again into the spare buffers when either changed, and
            // the pixels of each cell that turned clear or fogged added to the box.)
            if (land && (whole || recceChanged))
            {
                byte[] sight = FrontFog.Sight(fronts, viewer, recce, _spareBuffers);
                if (!whole)
                {
                    if (_sight == null || _sight.Length != sight.Length)
                        whole = true;
                    else
                        for (int c = 0; c < sight.Length && c < _cellX0.Length; c++)
                            if (FrontFog.Clear(sight[c]) != FrontFog.Clear(_sight[c]) && _cellX1[c] >= _cellX0[c])
                                (x0, y0, x1, y1) = (Math.Min(x0, _cellX0[c]), Math.Min(y0, _cellY0[c]), Math.Max(x1, _cellX1[c]), Math.Max(y1, _cellY1[c]));
                }
                (_sightBuffers, _spareBuffers) = (_spareBuffers, _sightBuffers);
                _sight = sight;
                _ownerVersion = fronts.OwnerVersion;
            }
            if (!whole)
                whole = x1 >= x0 && y1 >= y0 && 2L * (x1 - x0 + 1) * (y1 - y0 + 1) >= (long)Width * Height;
            if (whole)
                (x0, y0, x1, y1) = (0, 0, Width - 1, Height - 1);
            (X0, Y0, X1, Y1, Whole) = (x0, y0, x1, y1, whole);
            if (x1 < x0 || y1 < y0)
                return false;
            // (The recce's cover inside the box from nothing: outside it no recce circle changed, so it is as it was.)
            if (land)
            {
                for (int y = y0; y <= y1; y++)
                    Array.Clear(_recceCover, y * Width + x0, x1 - x0 + 1);
                for (int k = 0; k < recceCount; k++)
                    Circle(_recceCover, recce[k].At, recce[k].Nm, 1f, x0, y0, x1, y1);
            }
            Work(sensors, x0, y0, x1, y1);
            return true;
        }

        private static (double, double, double, double) Key(GeoPoint position, SensorProfile profile) =>
            (position.Lat, position.Lon, profile.AirNm, Math.Max(profile.SurfaceNm, profile.SubsurfaceNm));

        private static (double, double, double, double) RecceKey((GeoPoint At, double Nm) recce) => (recce.At.Lat, recce.At.Lon, recce.Nm, recce.Nm);

        // A sensor's two circles' box added to the dirty box.
        private void Grow((double Lat, double Lon, double Air, double Sea) key, ref int x0, ref int y0, ref int x1, ref int y1)
        {
            var at = new GeoPoint(key.Lat, key.Lon);
            Grow(at, key.Air, ref x0, ref y0, ref x1, ref y1);
            Grow(at, key.Sea, ref x0, ref y0, ref x1, ref y1);
        }

        private void Grow(GeoPoint at, double nm, ref int x0, ref int y0, ref int x1, ref int y1)
        {
            if (Box(at, nm, out int bx0, out int by0, out int bx1, out int by1))
                (x0, y0, x1, y1) = (Math.Min(x0, bx0), Math.Min(y0, by0), Math.Max(x1, bx1), Math.Max(y1, by1));
        }

        // The box (inclusive, clamped to the picture) of the pixels within `nm` of `at`: false for none.
        private bool Box(GeoPoint at, double nm, out int x0, out int y0, out int x1, out int y1)
        {
            x0 = y0 = x1 = y1 = 0;
            if (nm <= 0)
                return false;
            double cos = Math.Max(0.05, Math.Cos(at.Lat * Math.PI / 180));
            double dLat = nm / 60, dLon = nm / 60 / cos;
            y0 = Math.Max(0, (int)((at.Lat - dLat - _south) / _cellDeg));
            y1 = Math.Min(Height - 1, (int)((at.Lat + dLat - _south) / _cellDeg) + 1);
            x0 = Math.Max(0, (int)((at.Lon - dLon - _west) / _cellDeg));
            x1 = Math.Min(Width - 1, (int)((at.Lon + dLon - _west) / _cellDeg) + 1);
            return x1 >= x0 && y1 >= y0;
        }

        // The cover inside the box, from nothing: the home's land (or nothing, the land war on), the sensors' circles, then the land war's cells.
        private void Work(IReadOnlyList<(GeoPoint Position, SensorProfile Sensors)> sensors, int x0, int y0, int x1, int y1)
        {
            for (int y = y0; y <= y1; y++)
            {
                int row = y * Width;
                if (_cellOf != null)
                    Array.Clear(Cover, row + x0, x1 - x0 + 1);
                else
                    Array.Copy(_home, row + x0, Cover, row + x0, x1 - x0 + 1);
            }
            for (int k = 0; k < sensors.Count; k++)
            {
                var (position, profile) = sensors[k];
                Circle(Cover, position, profile.AirNm, 0.5f, x0, y0, x1, y1);
                Circle(Cover, position, Math.Max(profile.SurfaceNm, profile.SubsurfaceNm), 1f, x0, y0, x1, y1);
            }
            // (The land war on: the land by its cells' sight; land of no cell, neutral, only where our recce sees (never the bases' radars), our
            // home's (an islet of ours) clear as before; the sea's share by the sensors.)
            if (_cellOf == null)
                return;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int i = y * Width + x;
                    float cells = _cellShare[i], free = _freeLand[i];
                    if (cells <= 0 && free <= 0)
                        continue;
                    float land = cells > 0 && FrontFog.Clear(_sight[_cellOf[i]]) ? cells : 0;
                    Cover[i] = land + free * Math.Max(_home[i], _recceCover[i]) + (1 - cells - free) * Cover[i];
                }
        }

        // Clears (up to `level`) the pixels within `nm` of `at` inside the box, fading over the last EdgeShare of the radius.
        private void Circle(float[] cover, GeoPoint at, double nm, float level, int bx0, int by0, int bx1, int by1)
        {
            if (!Box(at, nm, out int x0, out int y0, out int x1, out int y1))
                return;
            (x0, y0, x1, y1) = (Math.Max(x0, bx0), Math.Max(y0, by0), Math.Min(x1, bx1), Math.Min(y1, by1));
            double cos = Math.Max(0.05, Math.Cos(at.Lat * Math.PI / 180));
            for (int y = y0; y <= y1; y++)
            {
                double lat = _south + (y + 0.5) * _cellDeg, dy = (lat - at.Lat) * 60;
                for (int x = x0; x <= x1; x++)
                {
                    double lon = _west + (x + 0.5) * _cellDeg, dx = (lon - at.Lon) * 60 * cos;
                    double share = Math.Sqrt(dx * dx + dy * dy) / nm;
                    if (share >= 1)
                        continue;
                    float c = share <= 1 - EdgeShare ? level : level * (float)((1 - share) / EdgeShare);
                    int i = y * Width + x;
                    if (c > cover[i])
                        cover[i] = c;
                }
            }
        }
    }
}
