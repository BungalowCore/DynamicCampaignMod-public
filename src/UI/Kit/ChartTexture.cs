using System;
using DynamicCampaignMod.Core.Sim;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework Q1.8, moved here for Q3.1) An order's chart painted from its mask (Core/Sim/AdmiraltyList.ChartMask: sea, land, coast, beyond)
    // into one texture of its own, made anew only when its size changes, its pixel buffer kept: the ADMIRALTY window's (Strategy/
    // AdmiraltyPictures) and the papers' (Report/PaperPictures), one each, so the two never paint over each other. The colours as the Career
    // setup's: the sea the game's dark navy, the land a dark green, its coast lighter, past the theatre slate.
    internal sealed class ChartTexture
    {
        private readonly string _owner;
        private UnityEngine.Texture2D _texture;
        private TextureSource _source;
        private UnityEngine.Color32[] _pixels;

        public ChartTexture(string owner)
        {
            _owner = owner;
        }

        // The chart painted, or null (said in the log).
        public ImageSource Paint(byte[] mask, int width, int height)
        {
            try
            {
                if (_pixels == null || _pixels.Length != mask.Length)
                    _pixels = new UnityEngine.Color32[mask.Length];
                UnityEngine.Color32[] pixels = _pixels;
                var sea = new UnityEngine.Color32(16, 32, 45, 255);
                var land = new UnityEngine.Color32(44, 58, 51, 255);
                var coast = new UnityEngine.Color32(86, 105, 92, 255);
                var beyond = new UnityEngine.Color32(10, 20, 28, 255);
                // (A texture's first row is its bottom one.)
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        byte kind = mask[y * width + x];
                        pixels[(height - 1 - y) * width + x] = kind == AdmiraltyList.Beyond ? beyond : kind == StartMap.Land ? land : kind == StartMap.Coast ? coast : sea;
                    }
                if (_texture == null || _texture.width != width || _texture.height != height)
                {
                    if (_texture != null)
                        UnityEngine.Object.Destroy(_texture);
                    _texture = new UnityEngine.Texture2D(width, height, UnityEngine.TextureFormat.RGBA32, false) { wrapMode = UnityEngine.TextureWrapMode.Clamp };
                    _source = new TextureSource(_texture);
                }
                _texture.SetPixels32(pixels);
                _texture.Apply(false, false);
                return _source;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"{_owner}: the order's chart can't be drawn: {e.Message}");
                return null;
            }
        }
    }
}
