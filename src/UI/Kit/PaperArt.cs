using System;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework M1g-2: the citation as the game's, the relief/promotion/outcome papers as the game's naval message; the game's
    // bkg_paper.png, 3000 x 3855, shrunk as MedalArt does) The game's own paper picture (its Pacific Strike Task Force campaign's
    // bkg_paper, the one its citations and message traffic are printed on), read through MedalArt at PaperSide pixels at most (about 3 MB, not
    // the 46 MB the game's loader keeps), under one owner of its own: decoded once, kept while the campaign screen is up, freed with every other
    // picture when the screen is torn down (WindowService.ForgetAll: for a battle or for good) and read again the next time a paper is shown. Without it (a game update moving it): null, the papers keep their flat paper colour.
    internal static class PaperArt
    {
        public const string Owner = "paper";
        public const string ArtRoot = "campaigns/pacific-strike-task-force/art", PaperFile = "bkg_paper.png";
        public const int PaperSide = 1024;

        // The paper picture, or null.
        public static TextureSource Picture()
        {
            try
            {
                return MedalArt.Load(ArtRoot, PaperFile, PaperSide, Owner);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"The game's paper can't be read: {e.Message}");
                return null;
            }
        }
    }
}
