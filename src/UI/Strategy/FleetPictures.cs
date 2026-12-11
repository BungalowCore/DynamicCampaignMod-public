using DynamicCampaignMod.Game.Units;
using DynamicCampaignMod.UI.Kit;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework Q1.2) The Fleet panel's pictures and unit names from the game: the unit file's type and class (UnitCatalog.TypeOf), its profile
    // (UnitImages.Profile: cached by class) and a nation's flag (the game's own dictionary).)
    internal sealed class FleetPictures : IFleetPictures
    {
        public static readonly FleetPictures Game = new FleetPictures();

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => UnitCatalog.TypeOf(unitIni);
        public ImageSource Profile(string unitIni) => UnitImages.Profile(unitIni);
        public ImageSource Flag(string nation) => UnitImages.Flag(nation);
        // (Looked up once a class.)
        private readonly System.Collections.Generic.Dictionary<string, bool> _references = new System.Collections.Generic.Dictionary<string, bool>();

        public bool HasReference(string unitIni)
        {
            if (!_references.TryGetValue(unitIni, out bool has))
                _references[unitIni] = has = UnitReference.Available(unitIni);
            return has;
        }

        // (As the DETAILS screen's Ref: the game told when its reference has no entry after all.)
        public void OpenReference(string unitIni)
        {
            if (!UnitReference.Open(unitIni))
                DynamicCampaignMod.Game.Session.GameAlerts.Raise("The game's unit reference has no entry for it.");
        }
    }
}
