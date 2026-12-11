using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Game.Units
{
    // ((Custom weapons) The snapshot keeps no pools nor prices: src/Game/Units/UnitCatalog.Stores.cs asks the game's own provider and pricer, which
    // this shim hasn't. The tests' catalogue gives the pools its tests need by hand (TestWorld.FixedCatalog); a snapshot made by this tool reads and
    // writes as before custom weapons.)
    internal sealed partial class UnitCatalog
    {
        private void AddPools(ShipSpec spec, string unitIni)
        {
        }

        public int AmmoYear(string ammo) => 0;
    }
}
