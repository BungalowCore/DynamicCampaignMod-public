using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using Noesis;

namespace DynamicCampaignMod.UI.Intel
{
    // ((Rework O6: the map at half size, with the pass tracks) A little chart of the whole theatre for the INTELLIGENCE window:
    // the game's heightmap's land and sea (Core/Sim/StartMap.Mask, as the Career setup's chart: the campaign map's own rendering can't be
    // embedded in a window) painted ONCE into a texture per theatre (its bounds), in the chart's colours (the sea the game's dark navy, the land
    // a dark green, its coast lighter), and where a point falls on it. Kept for the session; the window crops it (an ImageBrush's viewbox) for
    // the selected contact, and draws the pass tracks over it whole.
    internal static class IntelChart
    {
        public const int Width = 960;
        private static UnityEngine.Texture2D _texture;
        private static TextureSource _source;
        private static string _key;
        private static StartMap.Frame _frame;
        private static int _height;

        public static StartMap.Frame Frame => _frame;
        public static int Height => _height;

        // The theatre's chart (painted the first time, and again only for another theatre); null when it can't be painted.
        public static TextureSource Of(CampaignSim sim)
        {
            GeoBounds bounds = sim.State.Definition.bounds;
            if (bounds == null || sim.Nav?.Heights == null)
                return null;
            string key = $"{bounds.latMin},{bounds.latMax},{bounds.lonMin},{bounds.lonMax}";
            if (key == _key && _source != null)
                return _source;
            try
            {
                var frame = new StartMap.Frame { LatMin = bounds.latMin, LatMax = bounds.latMax, LonMin = bounds.lonMin, LonMax = bounds.lonMax };
                double cos = Math.Max(0.2, Math.Cos((frame.LatMin + frame.LatMax) / 2 * Math.PI / 180));
                int h = (int)Math.Round(Math.Min(720, Math.Max(240, Width * (frame.LatMax - frame.LatMin) / Math.Max(1, (frame.LonMax - frame.LonMin) * cos))));
                byte[] mask = StartMap.Mask(frame, sim.Nav.Heights.At, Width, h);
                var pixels = new UnityEngine.Color32[mask.Length];
                var sea = new UnityEngine.Color32(16, 32, 45, 255);
                var land = new UnityEngine.Color32(44, 58, 51, 255);
                var coast = new UnityEngine.Color32(86, 105, 92, 255);
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < Width; x++)
                    {
                        byte kind = mask[y * Width + x];
                        pixels[(h - 1 - y) * Width + x] = kind == StartMap.Land ? land : kind == StartMap.Coast ? coast : sea;
                    }
                if (_texture == null || _texture.height != h)
                {
                    if (_texture != null)
                        UnityEngine.Object.Destroy(_texture);
                    _texture = new UnityEngine.Texture2D(Width, h, UnityEngine.TextureFormat.RGBA32, false) { wrapMode = UnityEngine.TextureWrapMode.Clamp };
                    _source = new TextureSource(_texture);
                }
                _texture.SetPixels32(pixels);
                _texture.Apply(false, false);
                _frame = frame;
                _height = h;
                _key = key;
                return _source;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"INTEL: the theatre's chart can't be painted: {e.Message}");
                return null;
            }
        }

        // Where a point falls on the chart (its pixels), its longitude taken the theatre's way (past 180 in the Pacific).
        public static (double X, double Y) Place(GeoBounds bounds, GeoPoint p)
        {
            if (_frame == null)
                return (0, 0);
            double lon = SatelliteOrbits.Continuous(bounds, p.Lon);
            return StartMap.Place(_frame, p.Lat, lon, Width, _height);
        }

        // A polyline through `points` in the chart's pixels as path data ("M x,y L x,y ..."), or null for fewer than two.
        public static Geometry Line(GeoBounds bounds, IList<GeoPoint> points, double dx = 0, double dy = 0, double scale = 1)
        {
            if (points == null || points.Count < 2 || _frame == null)
                return null;
            var text = new StringBuilder();
            for (int i = 0; i < points.Count; i++)
            {
                var (x, y) = Place(bounds, points[i]);
                text.Append(i == 0 ? "M " : " L ").Append(((x - dx) * scale).ToString("0.#", CultureInfo.InvariantCulture)).Append(',')
                    .Append(((y - dy) * scale).ToString("0.#", CultureInfo.InvariantCulture));
            }
            return Geometry.Parse(text.ToString());
        }

        // A swath's band (its left edge out, its right edge back), closed, for a faint fill.
        public static Geometry Band(GeoBounds bounds, IList<GeoPoint> left, IList<GeoPoint> right)
        {
            if (left == null || right == null || left.Count < 2 || right.Count < 2 || _frame == null)
                return null;
            var text = new StringBuilder();
            for (int i = 0; i < left.Count; i++)
            {
                var (x, y) = Place(bounds, left[i]);
                text.Append(i == 0 ? "M " : " L ").Append(x.ToString("0.#", CultureInfo.InvariantCulture)).Append(',').Append(y.ToString("0.#", CultureInfo.InvariantCulture));
            }
            for (int i = right.Count - 1; i >= 0; i--)
            {
                var (x, y) = Place(bounds, right[i]);
                text.Append(" L ").Append(x.ToString("0.#", CultureInfo.InvariantCulture)).Append(',').Append(y.ToString("0.#", CultureInfo.InvariantCulture));
            }
            text.Append(" Z");
            return Geometry.Parse(text.ToString());
        }
    }
}
