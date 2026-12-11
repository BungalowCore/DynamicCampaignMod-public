using System.Collections.Generic;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// A hull's own loadout (0.20, after game 0.8.3: its variant's LoadoutVariant, ShipSpec.VariantLoadouts): a ship of the
// opening forces named after that variant sails it once in service; one given a loadout keeps it.
internal static class HullLoadoutTests
{
    // The test catalogue, with a cruiser whose Variant3 has the Late fit (in service from 1986).
    private sealed class Catalog : IUnitCatalog
    {
        private readonly IUnitCatalog _inner = new FixedCatalog();

        public ShipSpec Ship(string unitIni)
        {
            ShipSpec spec = _inner.Ship(unitIni);
            if (unitIni == "test_cg")
            {
                spec.Loadouts.Clear();
                spec.Loadouts.Add(new ShipLoadout { Name = "Default", Year = 0 });
                spec.Loadouts.Add(new ShipLoadout { Name = "Late", Year = 1986 });
                spec.VariantLoadouts["Variant3"] = "Late";
            }
            return spec;
        }

        public AircraftSpec Aircraft(string unitIni) => _inner.Aircraft(unitIni);
        public WeaponSpec Weapon(string ammo) => _inner.Weapon(ammo);
        public string DisplayName(string unitIni) => _inner.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _inner.ShipSpeedKnots(unitIni);
        public bool IsSubmarine(string unitIni) => _inner.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _inner.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _inner.AmmoCategory(ammo);
    }

    public static void AHullSailsItsOwnLoadoutOnceInService()
    {
        var catalog = new Catalog();
        var early = new Hull { UnitIni = "test_cg", Variant = "Variant3" };
        Shipyards.HullLoadout(catalog, early, 1985);
        Assert.True(early.Loadout == null, "1985: not yet in service, its class's default");
        var late = new Hull { UnitIni = "test_cg", Variant = "Variant3" };
        Shipyards.HullLoadout(catalog, late, 1986);
        Assert.True(late.Loadout == "Late", $"1986: its own ({late.Loadout})");
        var other = new Hull { UnitIni = "test_cg", Variant = "Variant1" };
        Shipyards.HullLoadout(catalog, other, 1990);
        Assert.True(other.Loadout == null, "another hull: none of its own");
        var given = new Hull { UnitIni = "test_cg", Variant = "Variant3", Loadout = "Default" };
        Shipyards.HullLoadout(catalog, given, 1990);
        Assert.True(given.Loadout == "Default", "one given a loadout keeps it");
    }
}
