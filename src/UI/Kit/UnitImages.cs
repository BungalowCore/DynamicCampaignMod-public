using System.Collections.Generic;
using Noesis;
using SeaPower;

namespace DynamicCampaignMod.UI.Kit
{
    // The game's unit pictures: profiles as the task force mode's tiles show them (its IniToProfileConverter:
    // ui/profiles/<ini>.png, null when a unit has none) and nation flags as the bottom bar shows them.
    internal static class UnitImages
    {
        private static readonly Dictionary<string, TextureSource> ProfileCache = new Dictionary<string, TextureSource>();

        public static TextureSource Profile(string unitIni)
        {
            if (string.IsNullOrEmpty(unitIni))
                return null;
            string key = unitIni.ToLowerInvariant().Replace("/", "_");
            if (!ProfileCache.TryGetValue(key, out TextureSource texture))
            {
                texture = Singleton<ResourceLoader>.Instance.getNoesisTextureSourceResource($"ui/profiles/{key}.png", suppressError: true, preMultipliedAlpha: true);
                ProfileCache[key] = texture;
            }
            return texture;
        }

        // ((Rework F4b: the images are made apart from the code) A commander's portrait from the mod's portraits folder
        // (Data/CommanderBook.Portrait: mod/portraits/manifest.json), read once a file; null when it can't be read (no photo then). No CPU copy kept (a portrait is only drawn).
        private static readonly Dictionary<string, TextureSource> PortraitCache = new Dictionary<string, TextureSource>();

        public static TextureSource Portrait(string file)
        {
            if (string.IsNullOrEmpty(file))
                return null;
            // ((1.0.1 package 7, item 6) One of the player's own pictures given to a commander (Core/Sim/CommanderView.MinePicture): read as his
            // pictures are (MyPortraits: cropped, sized, a file changed read again), never kept here.)
            if (file.StartsWith(Game.Session.Saves.MyPortraits, System.StringComparison.OrdinalIgnoreCase))
                return Start.MyPortraits.Load(file, out _);
            if (PortraitCache.TryGetValue(file, out TextureSource cached))
                return cached;
            TextureSource texture = null;
            UnityEngine.Texture2D image = null;
            try
            {
                if (System.IO.File.Exists(file))
                {
                    image = new UnityEngine.Texture2D(2, 2);
                    if (UnityEngine.ImageConversion.LoadImage(image, System.IO.File.ReadAllBytes(file), true))
                        texture = new TextureSource(image);
                }
            }
            catch (System.Exception e)
            {
                Plugin.Log.LogWarning($"A commander's portrait ({file}) can't be read: {e.Message}");
            }
            // ((F4b) Not read as an image: its texture freed.)
            if (texture == null && image != null)
                UnityEngine.Object.Destroy(image);
            PortraitCache[file] = texture;
            return texture;
        }

        // (Our nations by the game's flag keys ([NationFlags] in ui/Default/Settings_UI_General.ini, lower case): Hold the Gap's
        // "Czechoslovakia" is the game's "Czech" (the nation's name itself stays, campaign.json and Flags know it so).)
        public static TextureSource Flag(string nation)
        {
            if (nation == null || UI_Parameters.NationToFlagDictionary == null)
                return null;
            string key = nation.ToLowerInvariant();
            if (key == "czechoslovakia")
                key = "czech";
            return UI_Parameters.NationToFlagDictionary.TryGetValue(key, out TextureSource flag) ? flag : null;
        }
    }
}
