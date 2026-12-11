using System;
using System.Threading.Tasks;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Noesis;

namespace DynamicCampaignMod.UI.Intel
{
    // ((1.0.1 sat-globe) The SATELLITES tab's globe, painted ONCE per theatre into a texture (kept for the session, as IntelChart's
    // flat chart): Core/Geo/OrthoGlobe.Paint's land and sea (the theatre's own heightmap inside it, the world's coarse mask read once beyond:
    // Heightmap.World), the graticule, the world outside the theatre darkened under its hairline (as the campaign map: Map/GlobeOutline), the disc's
    // rim and a faint halo, in the chart's colours. Twice the panel's units for the whole disc (a crisp rim), once zoomed in (OrthoGlobe.TextureScale:
    // the heightmap's 0.05° is coarser than a panel unit there). The passes and our groups are drawn over it by the window
    // (IntelWindowViewModel.Satellites); nothing here runs again until another theatre's globe is asked for.
    // ((1.0.1, package 3, S1, S2) The pixels worked out off the game's frame (Task.Run: the mask's reading, the paint, the colours;
    // no Unity call there), only the upload (SetPixels32, Apply) on the game's thread when the window next asks (Of; Waiting tells it to ask);
    // the panel shows its plain background meanwhile. A failure is said once and remembered for that theatre: never read, thrown or warned again.)
    internal static class IntelGlobe
    {
        private static UnityEngine.Texture2D _texture;
        private static TextureSource _source;
        private static string _key, _paintingKey;
        // ((1.0.1, package 4) Every theatre whose globe failed, each remembered for the session.)
        private static readonly System.Collections.Generic.HashSet<string> _failed = new System.Collections.Generic.HashSet<string>();
        private static WorldMask _world;
        private static Task<(UnityEngine.Color32[] Pixels, int Width, int Height, string Said)> _painting;

        // A paint under way: the window asks again (Of) until it is done.
        public static bool Waiting => _painting != null;

        // The theatre's globe; null while it is painted (off the frame) or when it can't be.
        public static TextureSource Of(CampaignSim sim)
        {
            GeoBounds bounds = sim.State.Definition.bounds;
            if (bounds == null || sim.Nav?.Heights == null)
                return null;
            string key = $"{bounds.latMin},{bounds.latMax},{bounds.lonMin},{bounds.lonMax}";
            if (key == _key && _source != null)
                return _source;
            if (_failed.Contains(key))
                return null;
            if (_painting != null)
            {
                if (!_painting.IsCompleted)
                    return null;
                if (_paintingKey == key)
                    return Upload(key);
                // (Another theatre's, finished: dropped. ((1.0.1, package 3) A failure of it still said, and remembered for its theatre.))
                if (_painting.IsFaulted || _painting.IsCanceled)
                    Failed(_paintingKey, _painting.Exception?.GetBaseException());
                _painting = null;
            }
            Heightmap heights = sim.Nav.Heights;
            string path;
            try
            {
                path = Game.Session.GameFiles.HeightmapPath();
            }
            catch (Exception e)
            {
                return Failed(key, e);
            }
            _paintingKey = key;
            _painting = Task.Run(() => Paint(bounds, heights, path));
            return null;
        }

        // Off the frame: the world's mask (once), the kinds, the colours.
        private static (UnityEngine.Color32[] Pixels, int Width, int Height, string Said) Paint(GeoBounds bounds, Heightmap heights, string path)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            WorldMask world = _world ??= Heightmap.World(path);
            long read = timer.ElapsedMilliseconds;
            OrthoGlobe globe = OrthoGlobe.For(bounds);
            int scale = OrthoGlobe.TextureScale(globe.R);
            int w = (int)OrthoGlobe.Width * scale, h = (int)OrthoGlobe.Height * scale;
            byte[] kinds = globe.Paint(w, h, scale, (lat, lon) => globe.InTheatre(lat, lon) ? heights.At(lat, lon) >= 0 : world.Land(lat, lon));
            var pixels = new UnityEngine.Color32[kinds.Length];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    pixels[(h - 1 - y) * w + x] = Colour(kinds[y * w + x]);
            return (pixels, w, h, $"{timer.ElapsedMilliseconds} ms off the game's frame ({w} x {h}, R {globe.R:0}; the world's mask {read} ms of it)");
        }

        // On the game's thread: the finished pixels into the texture; a failure remembered.
        private static TextureSource Upload(string key)
        {
            Task<(UnityEngine.Color32[] Pixels, int Width, int Height, string Said)> done = _painting;
            _painting = null;
            _paintingKey = null;
            if (done.IsFaulted || done.IsCanceled)
                return Failed(key, done.Exception?.GetBaseException());
            try
            {
                var (pixels, w, h, said) = done.Result;
                if (_texture == null || _texture.width != w || _texture.height != h)
                {
                    if (_texture != null)
                        UnityEngine.Object.Destroy(_texture);
                    _texture = new UnityEngine.Texture2D(w, h, UnityEngine.TextureFormat.RGBA32, false) { wrapMode = UnityEngine.TextureWrapMode.Clamp };
                    _source = new TextureSource(_texture);
                }
                var timer = System.Diagnostics.Stopwatch.StartNew();
                _texture.SetPixels32(pixels);
                _texture.Apply(false, false);
                _key = key;
                Plugin.Log.LogInfo($"INTEL: the satellites' globe painted in {said}, uploaded in {timer.ElapsedMilliseconds} ms.");
                return _source;
            }
            catch (Exception e)
            {
                return Failed(key, e);
            }
        }

        private static TextureSource Failed(string key, Exception e)
        {
            if (key != null)
                _failed.Add(key);
            Plugin.Log.LogWarning($"INTEL: the satellites' globe can't be painted (not tried again this session): {e?.Message}");
            return null;
        }

        // A pixel's colour: its ground, the graticule over it, the world outside darkened, then the hairline and the rim.
        private static UnityEngine.Color32 Colour(byte kind)
        {
            byte ground = (byte)(kind & 0x0F);
            float r, g, b;
            switch (ground)
            {
                case OrthoGlobe.Sea: r = 16; g = 32; b = 45; break;
                case OrthoGlobe.Land: r = 44; g = 58; b = 51; break;
                case OrthoGlobe.Coast: r = 86; g = 105; b = 92; break;
                case OrthoGlobe.Halo: r = 22 + (124 - 22) * 0.06f; g = 24 + (192 - 24) * 0.06f; b = 27 + (255 - 27) * 0.06f; break;
                default: r = 22; g = 24; b = 27; break;
            }
            void Over(float cr, float cg, float cb, float a)
            {
                r += (cr - r) * a;
                g += (cg - g) * a;
                b += (cb - b) * a;
            }
            if ((kind & OrthoGlobe.Grid) != 0)
                Over(255, 255, 255, 0.08f);
            if ((kind & OrthoGlobe.Outside) != 0)
                Over(9, 12, 19, 0.55f);
            if ((kind & OrthoGlobe.Edge) != 0)
                Over(200, 208, 216, 0.45f);
            if ((kind & OrthoGlobe.Rim) != 0)
                Over(200, 208, 216, 0.28f);
            return new UnityEngine.Color32((byte)r, (byte)g, (byte)b, 255);
        }
    }
}
