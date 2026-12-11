using System;
using Noesis;
using SeaPower;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework M1g-1: the game's rank insignia for the navy, the navy emblem; Rework M1g-2: the Career panel's too) A small picture of
    // the game's own (its rank insignia, its navy emblems: Core/Sim/CareerRecord.InsigniaPath, EmblemPath) through the game's own loader, which
    // keeps it for the session as it keeps them for its own screens; null when the game has none or it can't be read (the mod's drawn shoulder
    // board, or nothing, then).
    internal static class GamePictures
    {
        public static TextureSource Load(string path)
        {
            if (path == null)
                return null;
            try
            {
                return Singleton<ResourceLoader>.Instance.getNoesisTextureSourceResource(path, suppressError: true, preMultipliedAlpha: true);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"The game's picture {path} can't be read: {e.Message}");
                return null;
            }
        }
    }
}
