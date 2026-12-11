using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework Q1.8) The ADMIRALTY window's pictures from the game: a commander's portrait (mod/portraits, UnitImages.Portrait: read once a
    // file), the game's rank insignia (GamePictures: its own loader, kept for the session), the order's chart painted into one texture (made
    // anew only when its size changes, as the Career setup's chart), and the game's alert line.)
    internal sealed class AdmiraltyPictures : IAdmiraltyPictures
    {
        public static readonly AdmiraltyPictures Game = new AdmiraltyPictures();

        private AdmiraltyPictures()
        {
            AdmiraltyViewModel.GameAlert = Alert;
        }

        private readonly Dictionary<string, ImageSource> _insignia = new Dictionary<string, ImageSource>();

        public ImageSource Portrait(string file) => UnitImages.Portrait(file);

        // The player's own picture: a mod portrait, or one of his own (read small, as the top bar's); none, no photo.
        public ImageSource PlayerPortrait(Core.State.CampaignState state)
        {
            string chosen = state?.Player?.Portrait;
            string file = PlayerCommander.PortraitPath(chosen, Commanders.Book(state).PortraitsPath, DynamicCampaignMod.Game.Session.Saves.MyPortraits);
            return file == null ? null : chosen.StartsWith(PlayerCommander.MinePrefix, StringComparison.Ordinal) ? Start.MyPortraits.Load(file, out _) : UnitImages.Portrait(file);
        }

        public ImageSource Flag(string nation) => nation == null ? null : UnitImages.Flag(nation);

        // (A ship's profile (the game's ui/profiles), for the organigram's task force lines.)
        public ImageSource Profile(string unitIni) => UnitImages.Profile(unitIni);

        public ImageSource Insignia(string path)
        {
            if (path == null)
                return null;
            if (!_insignia.TryGetValue(path, out ImageSource image))
                _insignia[path] = image = GamePictures.Load(path);
            return image;
        }

        // ((Rework Q3.1) The chart's own texture (Kit/ChartTexture: one for this window, the papers have theirs).)
        private static readonly ChartTexture ChartPicture = new ChartTexture("Admiralty");

        public ImageSource Chart(byte[] mask, int width, int height) => ChartPicture.Paint(mask, width, height);

        public void Alert(string message) => DynamicCampaignMod.Game.Session.GameAlerts.Raise(message);
    }
}
