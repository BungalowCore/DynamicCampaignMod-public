using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Stocks by supply class (0.18): a weapon's class from its ammunition file, any weapon of a class drawing on its stock,
// a captured base's stocks arming the captor, an older save's stocks by weapon converted.
public static class SupplyClassTests
{
    private static SupplyClass Of(WeaponSpec weapon) => SupplyClasses.Of(weapon);

    private static WeaponSpec Missile(string primary, bool asuw = false, bool land = false, bool air = false, bool skim = false, double rangeNm = 50) =>
        new WeaponSpec { Key = "m", Category = AmmoCategory.Missile, Primary = primary, Asuw = asuw, Land = land, AirLaunched = air, SeaSkimming = skim, RangeNm = rangeNm };

    public static void WeaponsFallIntoTheirClass()
    {
        var catalog = new FixedCatalog();
        var expected = new Dictionary<string, SupplyClass>
        {
            ["sam"] = SupplyClass.SurfaceToAir, ["aam"] = SupplyClass.AirToAir, ["ssm"] = SupplyClass.AntiShip, ["asm"] = SupplyClass.AntiShip,
            ["tlam"] = SupplyClass.LandAttack, ["bomb"] = SupplyClass.Bomb, ["torp"] = SupplyClass.Torpedo, ["mk46"] = SupplyClass.Torpedo,
            ["shell"] = SupplyClass.HeavyShell, ["chaff"] = SupplyClass.Countermeasure,
        };
        foreach (var e in expected)
            Assert.True(Of(catalog.Weapon(e.Key)) == e.Value, $"{e.Key}: {e.Value}, got {Of(catalog.Weapon(e.Key))}");

        // Air-launched surface attack: sea-skimming or a standoff range is anti-ship (AS-4, AS-6), else air-to-ground
        // (Maverick, anti-radar missiles).
        Assert.True(Of(Missile("ASuW", asuw: true, air: true, rangeNm: 150)) == SupplyClass.AntiShip, "an AS-4: anti-ship");
        Assert.True(Of(Missile("ASuW", asuw: true, air: true, rangeNm: 12)) == SupplyClass.AirToGround, "a Maverick: air-to-ground");
        Assert.True(Of(Missile("ASuW", asuw: true, air: true, skim: true, rangeNm: 20)) == SupplyClass.AntiShip, "a short sea-skimmer: anti-ship");
        Assert.True(Of(Missile("ASW")) == SupplyClass.AntiSubmarine, "an ASROC or SS-N-14: ASW weapons");
        Assert.True(Of(new WeaponSpec { Key = "rbu", Category = AmmoCategory.AntiSubmarine }) == SupplyClass.AntiSubmarine, "depth charges: ASW weapons");
        Assert.True(Of(new WeaponSpec { Key = "pod", Category = AmmoCategory.Other }) == SupplyClass.None, "a pod: no supply");
        Assert.True(Of(null) == SupplyClass.None, "unknown: none");

        // Guns: light below 40 mm, heavy from it, the calibre from the ammunition's name.
        Assert.True(SupplyClasses.CalibreMm("usn_cal_127mm") == 127 && SupplyClasses.CalibreMm("wp_30mm_ao18") == 30, "mm");
        Assert.True(System.Math.Abs(SupplyClasses.CalibreMm("usn_cal_05in") - 12.7) < 0.01 && System.Math.Abs(SupplyClasses.CalibreMm("usn_cal_3in50") - 76.2) < 0.01, "inches");
        Assert.True(Of(new WeaponSpec { Key = "wp_30mm_ao18", Category = AmmoCategory.Gun }) == SupplyClass.LightShell
                    && Of(new WeaponSpec { Key = "wp_40mm_bofors", Category = AmmoCategory.Gun }) == SupplyClass.HeavyShell, "light and heavy shells");

        // Stock keys: a class's name, or (an older save's) a weapon's.
        Assert.True(SupplyClasses.KeyFor(catalog, "AirToAir") == "AirToAir" && SupplyClasses.KeyFor(catalog, "aam") == "AirToAir", "keys");
        Assert.True(SupplyClasses.All.Length == 13 && SupplyClasses.All.All(c => SupplyClasses.OfKey(SupplyClasses.Key(c)) == c), "13 classes, round-trip");
    }

    // An aircraft's unfired anti-ship missiles go into the stock and a ship's different anti-ship missile rearms from it.
    public static void AnyWeaponOfAClassDrawsOnItsStock()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        BaseStock yokosuka = sim.State.StockOf("yokosuka");
        yokosuka.Ammo["AntiShip"] = 0;
        Logistics.Return(yokosuka, sim.Catalog, new Dictionary<string, int> { ["asm"] = 8, ["pod"] = 2 });
        Assert.True(yokosuka.AmmoOf("AntiShip") == 8 && !yokosuka.Ammo.ContainsKey("pod") && !yokosuka.Ammo.ContainsKey("asm"), "the aircraft's missiles in stock as anti-ship missiles, no pod");
        Hull ship = desron.Ships[0];
        ship.Ammo["ssm"] = 0;
        sim.Advance(sim.State.Now.AddHours(3));
        Assert.True(ship.Ammo["ssm"] == 8 && yokosuka.AmmoOf("AntiShip") == 0, $"the ship's Harpoons from them ({ship.Ammo["ssm"]}, {yokosuka.AmmoOf("AntiShip")} left)");
    }

    // A captured air base's stocks, laid in for Blue's Sparrows, arm the captor's aircraft with their AA-11s.
    public static void CapturedStocksArmTheCaptor()
    {
        CampaignSim sim = TestWorld.NewSim();
        var soviet = new LoadoutSpec { Name = "AirToAir", Weapons = { ["aa11"] = 4 }, FuelKg = 6000 };
        BaseStock kadena = sim.State.StockOf("kadena");
        Assert.True(Logistics.CanArm(kadena, sim.Catalog, soviet, 4) == 4 && !kadena.Ammo.ContainsKey("aa11"), "(no AA-11 as such at Kadena)");
        // ((Rework N2) A capture keeps 5 % of the stock: enough Sparrows there that 5 % arms four.)
        kadena.Ammo["AirToAir"] = 400;
        sim.Invasions.Capture(sim.State.Definition.Base("kadena"), "red", new List<GroundUnit>());
        int held = kadena.AmmoOf("AirToAir");
        Assert.True(held >= 16 && Logistics.CanArm(kadena, sim.Catalog, soviet, 4) == 4, $"red arms at Kadena ({held} air-to-air missiles)");
        Logistics.Take(kadena, sim.Catalog, new Dictionary<string, int> { ["aa11"] = 16 }, 24);
        Assert.True(kadena.AmmoOf("AirToAir") == held - 16, "the AA-11s taken from the Sparrows' stock");
    }

    // An older save (stocks by weapon): converted once by class when loaded, and each air base's floor added to its target.
    public static void OlderSavesStocksAreByClass()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        int floor = Logistics.TypicalSquadron(state, sim.Catalog, "blue").AmmoOf("AirToAir");
        state.StocksByClass = false;
        BaseStock kadena = state.StockOf("kadena");
        kadena.Ammo.Clear();
        kadena.Add("aam", 30);
        kadena.Add("asm", 5);
        kadena.Add("ssm", 7);
        kadena.Add("pod", 3);
        BaseStock cck = state.TargetOf("ching_chuan_kang");
        cck.Ammo.Clear();
        var convoy = new TaskForce { Id = state.NextId(), Name = "Convoy", SideId = "blue", Convoy = new Convoy { ToBaseId = "kadena" } };
        convoy.Convoy.Cargo.Add("sam", 12);
        state.TaskForces.Add(convoy);
        var airlift = new PendingFlight { Id = state.NextId(), Airlift = new AirliftLoad { ToBaseId = "kadena" } };
        airlift.Airlift.Cargo.Add("torp", 2);
        airlift.Airlift.From["atsugi"] = new BaseStock();
        airlift.Airlift.From["atsugi"].Add("torp", 2);
        state.PendingFlights.Add(airlift);

        var loaded = new CampaignSim(state, sim.Nav, sim.Catalog);
        Assert.True(loaded.State.StocksByClass, "converted");
        Assert.True(kadena.AmmoOf("AirToAir") == 30 && kadena.AmmoOf("AntiShip") == 12 && kadena.Ammo.Count == 2, $"stock by class: {string.Join(", ", kadena.Ammo.Select(a => a.Key + "=" + a.Value))}");
        Assert.True(convoy.Convoy.Cargo.AmmoOf("SurfaceToAir") == 12 && !convoy.Convoy.Cargo.Ammo.ContainsKey("sam"), "a convoy's cargo too");
        Assert.True(airlift.Airlift.Cargo.AmmoOf("Torpedo") == 2 && airlift.Airlift.From["atsugi"].AmmoOf("Torpedo") == 2, "an airlift's load and where it came from");
        Assert.True(cck.AmmoOf("AirToAir") == floor, $"an air base with no aircraft wants a squadron's missiles ({cck.AmmoOf("AirToAir")} of {floor})");
        new CampaignSim(state, sim.Nav, sim.Catalog);
        Assert.True(kadena.AmmoOf("AirToAir") == 30 && cck.AmmoOf("AirToAir") == floor, "once only");
    }
}
