using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

namespace DynamicCampaignMod.UI.Start
{
    // ((Rework Q4.3) The start screen's pictures from the game: its flags and profiles, a rank insignia, the ribbons (kept while the screen's
    // owner holds them: Kit/MedalArt, freed as a start screen closes the campaign's menu pages for the map or the menu).)
    internal sealed class StartPictures : IStartPictures
    {
        public const string Owner = "start screen";
        public static readonly StartPictures Game = new StartPictures();

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => FleetPictures.Game.TypeOf(unitIni);
        public ImageSource Profile(string unitIni) => FleetPictures.Game.Profile(unitIni);
        public ImageSource Flag(string nation) => FleetPictures.Game.Flag(nation);
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
        public ImageSource Insignia(string path) => GamePictures.Load(path);
        public ImageSource Portrait(string file) => UnitImages.Portrait(file);
        public ImageSource Ribbon(AwardBook book, AwardDefinition award) => MedalArt.Load(book, award.ribbon, 100, Owner);
    }
}
