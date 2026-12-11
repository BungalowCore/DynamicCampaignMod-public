using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using Noesis;
using Path = System.IO.Path;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework M1e: the game's own medal art for every nation) The game's medal, ribbon and seal pictures (its Pacific Strike
    // Task Force campaign's art, AwardBook.artRoot) read at run time from its StreamingAssets, never copied into the mod: a mod's override under
    // "user" first, then "original" (as Game/Session/GameFiles reads the terrain). As M1d's MyPortraits: decoded into a small texture (at most
    // the size asked, a copy made on the graphics card, the full one destroyed), kept while a window that showed it is open (its owner: the
    // citation, the Career panel) and destroyed once no window holds it (Release). A file missing or unreadable: null (the view draws the ribbon
    // from its stripes and shows the card without the picture), tried again the next time a window asks.
    internal static class MedalArt
    {
        private sealed class Entry
        {
            public UnityEngine.Texture2D Texture;
            public TextureSource Source;
            public readonly HashSet<string> Owners = new HashSet<string>();
        }

        private static readonly Dictionary<string, Entry> Cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> Missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // The file of an art path, or null when the game has none.
        public static string FileOf(AwardBook book, string relative) => book == null ? null : FileOf(book.artRoot, relative);

        // ((Rework M1g-2) Under any folder of the game's StreamingAssets: the paper, PaperArt.)
        public static string FileOf(string artRoot, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative))
                return null;
            string assets = UnityEngine.Application.streamingAssetsPath;
            foreach (string layer in new[] { "user", "original" })
            {
                string file = Path.Combine(assets, layer, (artRoot ?? "").Replace('/', Path.DirectorySeparatorChar), relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(file))
                    return file;
            }
            return null;
        }

        // A picture at most `maxSide` pixels a side, held by `owner`; null when there is none.
        public static TextureSource Load(AwardBook book, string relative, int maxSide, string owner) =>
            book == null ? null : Load(book.artRoot, relative, maxSide, owner);

        public static TextureSource Load(string artRoot, string relative, int maxSide, string owner)
        {
            string file = FileOf(artRoot, relative);
            if (file == null)
                return null;
            string key = $"{file}|{maxSide}";
            if (Cache.TryGetValue(key, out Entry kept))
            {
                kept.Owners.Add(owner);
                return kept.Source;
            }
            UnityEngine.Texture2D raw = null;
            try
            {
                raw = new UnityEngine.Texture2D(2, 2, UnityEngine.TextureFormat.RGBA32, false);
                if (!UnityEngine.ImageConversion.LoadImage(raw, File.ReadAllBytes(file), true))
                {
                    UnityEngine.Object.Destroy(raw);
                    return null;
                }
                UnityEngine.Texture2D texture = Shrunk(raw, maxSide);
                var entry = new Entry { Texture = texture, Source = new TextureSource(texture) };
                entry.Owners.Add(owner);
                Cache[key] = entry;
                return entry.Source;
            }
            catch (Exception e)
            {
                if (Missing.Add(file))
                    Plugin.Log.LogWarning($"Medal art: {Path.GetFileName(file)} can't be read: {e.Message}");
                if (raw != null)
                    UnityEngine.Object.Destroy(raw);
                return null;
            }
        }

        private static UnityEngine.Texture2D Shrunk(UnityEngine.Texture2D raw, int maxSide)
        {
            int side = Math.Max(raw.width, raw.height);
            if (side <= maxSide)
                return raw;
            double scale = (double)maxSide / side;
            var small = new UnityEngine.Texture2D(Math.Max(1, (int)Math.Round(raw.width * scale)), Math.Max(1, (int)Math.Round(raw.height * scale)),
                                                  UnityEngine.TextureFormat.RGBA32, false);
            if (UnityEngine.Graphics.ConvertTexture(raw, small))
            {
                UnityEngine.Object.Destroy(raw);
                return small;
            }
            UnityEngine.Object.Destroy(small);
            return raw;
        }

        // `owner`'s window closed: the pictures no other window holds destroyed.
        public static void Release(string owner)
        {
            foreach (string key in Cache.Keys.ToList())
            {
                Entry entry = Cache[key];
                entry.Owners.Remove(owner);
                if (entry.Owners.Count > 0)
                    continue;
                Cache.Remove(key);
                if (entry.Texture != null)
                    UnityEngine.Object.Destroy(entry.Texture);
            }
        }

        // Every picture destroyed (WindowService.ForgetAll: the campaign screen torn down, for a battle or for good).
        public static void ReleaseAll()
        {
            foreach (Entry entry in Cache.Values)
                if (entry.Texture != null)
                    UnityEngine.Object.Destroy(entry.Texture);
            Cache.Clear();
        }

        // How many pictures are held (the test menu, the log).
        public static int Held => Cache.Count;
    }
}
