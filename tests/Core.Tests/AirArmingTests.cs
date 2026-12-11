using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.1 package 5, item 13: the ammo always available in the tutorial) The tutorial's lesson 9 was blocked:
// another mod's AIM-9M read as a surface-to-air missile ("Not enough at Sinop Airfield: surface-to-air missiles: 0 of 8"). The game's loader now
// marks any missile on an aircraft's hardpoint air-launched (Game/Units/UnitCatalog); here: no aircraft weapon of either snapshot is a SAM,
// every campaign's starting fields can arm one of each loadout in service of their aircraft, and the tutorial's stocks never run out.
internal static class AirArmingTests
{
    private static readonly string[] Campaigns =
        { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" };

    // No weapon in any aircraft's loadout, of the 1972 and the 1985 snapshot, is of the surface-to-air class.
    public static void NoAircraftWeaponIsASam()
    {
        foreach (int year in new[] { 1972, 1985 })
        {
            SnapshotCatalog catalog = SnapshotCatalog.Load(year);
            var sams = new List<string>();
            foreach (var aircraft in catalog.Data.Aircraft)
                foreach (LoadoutSpec loadout in aircraft.Value.Loadouts)
                    foreach (string weapon in loadout.Weapons.Keys)
                        if (SupplyClasses.Of(catalog.Weapon(weapon), aircraft: true) == SupplyClass.SurfaceToAir)
                            sams.Add($"{aircraft.Key} {loadout.Name}: {weapon}");
            Assert.True(sams.Count == 0, $"{year}: aircraft weapons read as SAMs: {string.Join("; ", sams.Distinct().Take(10))}");
        }
    }

    // Every campaign's starting fields (the tutorial's too) can arm at least one aircraft with each loadout in service of the aircraft types
    // their squadrons fly, from the field's stock at the start (Logistics.CanArm).
    public static void EveryStartingFieldArmsEachLoadout()
    {
        var short_ = new List<string>();
        foreach (string folder in Campaigns)
        {
            CampaignDefinition definition = LandFrontTests.Definition(folder);
            SnapshotCatalog catalog = SnapshotCatalog.Load(definition.start.Year);
            foreach (SideDefinition side in definition.sides)
            {
                CampaignState state = StateFactory.Create(definition, catalog, new StartOptions { NewRules = true, PlayerSideId = side.id });
                var checkedAt = new HashSet<(string, string, string)>();
                foreach (Squadron squadron in state.Squadrons.Where(q => q.BaseId != null && state.Base(q.BaseId) != null && state.OwnerOf(q.BaseId) == q.SideId))
                    foreach (string type in squadron.Airframes.Select(a => a.UnitIni).Distinct())
                        foreach (LoadoutSpec loadout in catalog.Aircraft(type).LoadoutsIn(state.Now.Year))
                        {
                            if (!checkedAt.Add((squadron.BaseId, type, loadout.Name)))
                                continue;
                            if (Logistics.CanArm(state.StockOf(squadron.BaseId), catalog, loadout, 1) < 1)
                                short_.Add($"{folder} ({side.id}): {squadron.BaseId} can't arm {type} {loadout.Name}");
                        }
            }
        }
        Console.WriteLine($"    {short_.Count} loadouts a starting field can't arm");
        Assert.True(short_.Count == 0, string.Join("; ", short_.Distinct().Take(15)));
    }

    // (No load order: a missile file with no air-launch flag (the fixture's ship SAM, "sam") on an aircraft's pylon is armed
    // from the air-to-air stock (SupplyClasses `aircraft`), while the same weapon, before and after an aircraft carrying it is loaded and armed,
    // stays a surface-to-air missile for ships: the shared weapon is never changed.)
    public static void AShipsMissileStaysASamWhateverAnAircraftCarries()
    {
        var catalog = new FixedCatalog();
        WeaponSpec sam = catalog.Weapon("sam");
        Assert.True(!sam.AirLaunched && SupplyClasses.Of(sam) == SupplyClass.SurfaceToAir, "(the fixture's SAM, no air-launch flag)");
        var loadout = new LoadoutSpec { Name = "Odd", Weapons = { ["sam"] = 2 }, FuelKg = 1000 };
        var stock = new BaseStock { JetFuelT = 100 };
        stock.Add(SupplyClasses.Key(SupplyClass.AirToAir), 4);
        Assert.True(Logistics.CanArm(stock, catalog, loadout, 5) == 2, "on a pylon: armed from the air-to-air stock");
        catalog.Aircraft(catalog.Aircraft("usaf_f-15c") != null ? "usaf_f-15c" : "usn_p-3c");
        Logistics.Take(stock, catalog, loadout.Weapons, 1);
        Assert.True(!catalog.Weapon("sam").AirLaunched && SupplyClasses.Of(catalog.Weapon("sam")) == SupplyClass.SurfaceToAir
                    && SupplyClasses.ByClass(catalog, new Dictionary<string, int> { ["sam"] = 2 }).ContainsKey(SupplyClasses.Key(SupplyClass.SurfaceToAir)),
                    "a ship's launcher of it: still a SAM");
    }

    // The tutorial: a base of the player's emptied fills up again at the next step, to Plenty of every class and fuel; one of the enemy's and
    // another campaign's are left as they are.
    public static void TheTutorialsAmmoNeverRunsOut()
    {
        CampaignDefinition tutorial = LandFrontTests.Definition("black_sea_1985_tutorial");
        SnapshotCatalog catalog = SnapshotCatalog.Load(tutorial.start.Year);
        CampaignState state = StateFactory.Create(tutorial, catalog, new StartOptions { NewRules = true, PlayerSideId = "blue" });
        var sim = new CampaignSim(state, GameMasterWorlds.Nav("black_sea_1985_tutorial"), catalog);
        sim.Weather.Sample = (p, utc) => default;
        string ours = tutorial.bases.First(b => state.OwnerOf(b.id) == "blue").id, theirs = tutorial.bases.First(b => state.OwnerOf(b.id) == "red").id;
        Assert.True(state.StockOf(ours).AmmoOf(SupplyClasses.Key(SupplyClass.SurfaceToAir)) >= TutorialStocks.Plenty, "full from the start, a SAM's class too");
        state.StockOf(ours).Clear();
        state.StockOf(theirs).Clear();
        sim.Supply.Update();
        BaseStock stock = state.StockOf(ours);
        Assert.True(Enum.GetValues(typeof(SupplyClass)).Cast<SupplyClass>().Where(c => c != SupplyClass.None).All(c => stock.AmmoOf(SupplyClasses.Key(c)) >= TutorialStocks.Plenty)
                    && stock.JetFuelT >= TutorialStocks.PlentyFuelT && stock.ShipFuelT >= TutorialStocks.PlentyFuelT, $"{ours} full again");
        Assert.True(state.StockOf(theirs).AmmoOf(SupplyClasses.Key(SupplyClass.AirToAir)) < TutorialStocks.Plenty, "the enemy's not");

        CampaignDefinition other = LandFrontTests.Definition("pacific_1985_red_tide");
        CampaignState elsewhere = StateFactory.Create(other, SnapshotCatalog.Load(other.start.Year), new StartOptions { NewRules = true, PlayerSideId = "red" });
        string base1 = other.bases.First(b => elsewhere.OwnerOf(b.id) == "red").id;
        elsewhere.StockOf(base1).Clear();
        TutorialStocks.Keep(elsewhere);
        Assert.True(elsewhere.StockOf(base1).IsEmpty, "another campaign untouched");
    }
}
