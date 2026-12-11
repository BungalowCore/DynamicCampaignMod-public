using System;
using System.Diagnostics;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using UnityEngine;
using GeoBounds = DynamicCampaignMod.Core.Data.GeoBounds;
using TextureFormat = UnityEngine.TextureFormat;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // (H TEST 1, K3: a political-map tint by side, subtle, in the same texture approach, with a toggle in the map options and an F7 perf
    // toggle) The land war's tint (Core/Sim/Fronts/LandTint: each side's wash, stronger by the borders and
    // the front) as ONE texture over the land map's raster window, draped on the globe under the fog by UI/Map/GlobeDrape (globe
    // map, package 2): a zoom or a pan costs nothing. Painted again only when cells change hands (FrontLayer passes the new line; LandTint
    // repaints only what changed). Uploaded whole once, then kept on the GPU only; a paint uploads only the rectangles
    // LandTint repainted (a small staging texture copied across: Graphics.CopyTexture; without it, the whole). Switched off (Options "Land
    // tinted by side", LAYERS, the test menu's perf toggle): the GPU's texture let go, the picture kept (switched back on: one upload, no
    // build); under the deployment scene only taken off the drape.
    internal sealed class TintLayer
    {
        // (MapPerf) The tint's builds and repaints since the last read, their time (Stopwatch ticks), the last one's pixels.
        public static int Paints, LastPixels;
        public static long PaintTicks;

        private readonly CampaignSim _sim;
        private Texture2D _texture, _staging;
        private uint[] _stagingPixels;
        private bool _partial, _attached;
        private LandTint _tint;
        private bool _failed;

        public TintLayer(CampaignSim sim) => _sim = sim;

        public void Attach() => _attached = _sim.Fronts?.On == true;

        public void Detach()
        {
            _attached = false;
            Release(all: true);
        }

        // A few times a second (FrontLayer.Refresh): shown or not (`release`: let its texture and buffers go, the option or the perf toggle off;
        // else only off the drape, as under the deployment scene, so showing it again costs no new build); `lines` the front, `linesChanged`
        // when it is new.
        public void Refresh(bool shown, FrontLines lines, bool linesChanged, bool release = true)
        {
            if (!_attached || _failed)
                return;
            if (!shown)
            {
                GlobeDrape.Tint(null, false, 0, 0, 0, 0);
                if (release)
                    Release();
                return;
            }
            try
            {
                long start = Stopwatch.GetTimestamp();
                if (_tint == null)
                {
                    _tint = new LandTint(_sim.Fronts, _sim.State.PlayerSideId, lines);
                    Plugin.Log.LogInfo($"Land tint: {_tint.Width} x {_tint.Height} pixels of {_tint.PixelDeg:0.00}° ({_tint.Bytes / 1048576.0:0.0} MB here, "
                                       + $"{_tint.Width * _tint.Height * 4 / 1048576.0:0.0} MB on the GPU), built in {_tint.BuildMs:0} ms.");
                }
                else if (linesChanged || _texture == null)
                    _tint.Update(lines);
                if (_texture == null)
                {
                    // (The whole picture once, the texture then kept on the GPU only (no CPU copy): later paints upload their
                    // rectangles only (Graphics.CopyTexture from a small staging texture); switched back on, only this upload, no new build.)
                    _partial = SystemInfo.copyTextureSupport != UnityEngine.Rendering.CopyTextureSupport.None;
                    _texture = new Texture2D(_tint.Width, _tint.Height, TextureFormat.RGBA32, false)
                    {
                        filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "DCM land tint", hideFlags = HideFlags.HideAndDontSave,
                    };
                    _texture.SetPixelData(_tint.Pixels, 0);
                    _texture.Apply(false, makeNoLongerReadable: _partial);
                    _tint.Dirty.Clear();
                    Count(start, _tint.Width * _tint.Height);
                }
                else if (_tint.Dirty.Count > 0)
                {
                    int pixels = 0;
                    if (_partial)
                        foreach (var (x, y, w, h) in _tint.Dirty)
                        {
                            Upload(x, y, w, h);
                            pixels += w * h;
                        }
                    else
                    {
                        _texture.SetPixelData(_tint.Pixels, 0);
                        _texture.Apply(false);
                        pixels = _tint.Width * _tint.Height;
                    }
                    _tint.Dirty.Clear();
                    Count(start, pixels);
                }
                // ((Globe map, package 2) Draped on the sphere (GlobeDrape: nothing happens there unless the texture or its box
                // changed).)
                GlobeDrape.Tint(_texture, true, _tint.South, _tint.North, _tint.West, _tint.East);
            }
            catch (Exception e)
            {
                _failed = true;
                Release(all: true);
                Plugin.Log.LogError($"Land tint: switched off after an error (the land is not tinted): {e}");
            }
        }

        private void Count(long start, int pixels)
        {
            // ((Globe map, package 5) After every upload of the texture (the drape keeps it): a still globe rendered again (GlobeIdle).)
            GlobeIdle.Wake(GlobeIdle.Tint);
            Paints++;
            LastPixels = pixels;
            PaintTicks += Stopwatch.GetTimestamp() - start;
        }

        // A rectangle of the picture (x, y from the south) put on the GPU: into the staging texture (grown as needed), then copied across.
        private void Upload(int x, int y, int w, int h)
        {
            if (_staging == null || _staging.width < w || _staging.height < h)
            {
                if (_staging != null)
                    UnityEngine.Object.Destroy(_staging);
                int sw = Math.Max(w, _staging?.width ?? 0), sh = Math.Max(h, _staging?.height ?? 0);
                _staging = new Texture2D(sw, sh, TextureFormat.RGBA32, false) { name = "DCM land tint (staging)", hideFlags = HideFlags.HideAndDontSave };
                _stagingPixels = new uint[sw * sh];
            }
            int stride = _staging.width;
            for (int row = 0; row < h; row++)
                Array.Copy(_tint.Pixels, (y + row) * _tint.Width + x, _stagingPixels, row * stride, w);
            _staging.SetPixelData(_stagingPixels, 0);
            _staging.Apply(false);
            Graphics.CopyTexture(_staging, 0, 0, 0, 0, w, h, _texture, 0, 0, x, y);
        }

        // The GPU's side let go (the texture, the staging one); the picture itself (LandTint) kept unless `all`, so switching it back on costs
        // one upload, not a build.
        private void Release(bool all = false)
        {
            // ((Globe map, package 2) The globe's drape lets go of the texture before it is destroyed.)
            GlobeDrape.Tint(null, false, 0, 0, 0, 0);
            if (_texture != null)
                UnityEngine.Object.Destroy(_texture);
            if (_staging != null)
                UnityEngine.Object.Destroy(_staging);
            _texture = _staging = null;
            _stagingPixels = null;
            if (all)
                _tint = null;
        }
    }
}
