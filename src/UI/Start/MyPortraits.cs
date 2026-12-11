using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Noesis;
using Path = System.IO.Path;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework M1d) The player's own pictures from "My portraits" (beside the saves), read for the setup
    // screen's picker with care, as anything can be dropped there: a file over MaxBytes skipped (said in the picker's note), decoded into a
    // small RGBA texture (LoadImage, made unreadable: no copy kept in memory), shrunk to at most MaxSide pixels a side (Graphics.ConvertTexture,
    // the full-size one destroyed), kept by its path, write time and length, so a file changed is read again; a file that couldn't be read is
    // not kept (tried again on Refresh); Refresh destroys the textures of files gone or changed (Prune). The mod's own portraits stay
    // UnitImages'.
    // ((1.0.1 portrait, a player: "my uploaded portrait is very blurry") No longer shrunk to 256 px on its long side (a photo came out about
    // 256 x 170, then stretched two to three times over by the Career panel's portrait): cropped to 4:5 about its middle and brought to
    // Width x Height, the mod's own portraits' size (mod/portraits), on the graphics card from its mipmaps (Fitted).)
    internal static class MyPortraits
    {
        public const long MaxBytes = 4L * 1024 * 1024;
        public const int Width = 384, Height = 480;

        private sealed class Entry
        {
            public string Stamp;
            public UnityEngine.Texture2D Texture;
            public TextureSource Source;
        }

        private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        // A file's picture, or null (too big: `tooBig`; not a picture the engine reads).
        public static TextureSource Load(string file, out bool tooBig)
        {
            tooBig = false;
            var info = new FileInfo(file);
            if (!info.Exists)
                return null;
            if (info.Length > MaxBytes)
            {
                tooBig = true;
                Drop(file);
                return null;
            }
            string stamp = $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
            if (Cache.TryGetValue(file, out Entry kept) && kept.Stamp == stamp)
                return kept.Source;
            Drop(file);
            UnityEngine.Texture2D raw = null;
            try
            {
                // (With mipmaps, made as it loads: the one step down to Width x Height reads the level of its size, not a few pixels of a photo.)
                raw = new UnityEngine.Texture2D(2, 2, UnityEngine.TextureFormat.RGBA32, true);
                if (!UnityEngine.ImageConversion.LoadImage(raw, File.ReadAllBytes(file), true))
                {
                    UnityEngine.Object.Destroy(raw);
                    return null;
                }
                UnityEngine.Texture2D texture = Fitted(raw);
                var entry = new Entry { Stamp = stamp, Texture = texture, Source = new TextureSource(texture) };
                Cache[file] = entry;
                return entry.Source;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"My portraits: {Path.GetFileName(file)} can't be read: {e.Message}");
                if (raw != null)
                    UnityEngine.Object.Destroy(raw);
                return null;
            }
        }

        // ((1.0.1 portrait) Its 4:5 window about the middle (Crop), drawn into a Width x Height render texture on the graphics card (the source
        // unreadable), read back into a texture of its own, made unreadable in turn; the full one destroyed. As it is when the copy fails.)
        private static UnityEngine.Texture2D Fitted(UnityEngine.Texture2D raw)
        {
            var (scale, offset) = Crop(raw.width, raw.height);
            UnityEngine.RenderTexture before = UnityEngine.RenderTexture.active;
            UnityEngine.RenderTexture target = null;
            UnityEngine.Texture2D fitted = null;
            try
            {
                raw.filterMode = UnityEngine.FilterMode.Trilinear;
                target = UnityEngine.RenderTexture.GetTemporary(Width, Height, 0, UnityEngine.RenderTextureFormat.ARGB32);
                UnityEngine.Graphics.Blit(raw, target, new UnityEngine.Vector2(scale.X, scale.Y), new UnityEngine.Vector2(offset.X, offset.Y));
                UnityEngine.RenderTexture.active = target;
                // ((1.0.1 package 5: an uploaded portrait still looked rough drawn small) With its mip chain, made as it is
                // read back (Apply's first true), as the mod's own portraits have theirs (UnitImages.Portrait: LoadImage into a texture with mips).
                fitted = new UnityEngine.Texture2D(Width, Height, UnityEngine.TextureFormat.RGBA32, true);
                fitted.ReadPixels(new UnityEngine.Rect(0, 0, Width, Height), 0, 0, false);
                fitted.Apply(true, true);
                UnityEngine.Object.Destroy(raw);
                return fitted;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"My portraits: not fitted to {Width} x {Height} ({e.Message}); kept as it is.");
                if (fitted != null)
                    UnityEngine.Object.Destroy(fitted);
                return raw;
            }
            finally
            {
                UnityEngine.RenderTexture.active = before;
                if (target != null)
                    UnityEngine.RenderTexture.ReleaseTemporary(target);
            }
        }

        // The 4:5 window of a picture `width` x `height` about its middle, as the share of it taken each way and where that starts (its UV
        // scale and offset): a wider one loses its sides, a taller one its top and bottom.
        internal static ((float X, float Y) Scale, (float X, float Y) Offset) Crop(int width, int height)
        {
            double aspect = (double)width / Math.Max(1, height), wanted = (double)Width / Height;
            float x = aspect > wanted ? (float)(wanted / aspect) : 1, y = aspect > wanted ? 1 : (float)(aspect / wanted);
            return ((x, y), ((1 - x) / 2, (1 - y) / 2));
        }

        // The textures of every file not in `files` destroyed (gone, or renamed); a changed one is replaced on its Load.
        public static void Prune(IEnumerable<string> files)
        {
            var keep = new HashSet<string>(files ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (string file in Cache.Keys.Where(f => !keep.Contains(f)).ToList())
                Drop(file);
        }

        private static void Drop(string file)
        {
            if (!Cache.TryGetValue(file, out Entry entry))
                return;
            Cache.Remove(file);
            if (entry.Texture != null)
                UnityEngine.Object.Destroy(entry.Texture);
        }
    }
}
