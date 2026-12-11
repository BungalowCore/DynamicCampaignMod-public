using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// 0.23, a player on 0.22.1: a Coontz showed "RGM-84C 0/2" where the game loads 8.
// Another mod's own systems/weapons.ini hid the game's from the campaign (1 round a launcher container); the battle sailed it
// with the game's 8 and the campaign charged what it fired against its 2, dropping the rest without a word. The read is the
// Game layer's (ShipStores); here the logs' pure parts: what a ship brings in beyond its stock, what it fires beyond it.
internal static class LauncherStockTests
{
    // DESRON 15 at sea against the East Sea Fleet flotilla (as DamageTests).
    private static (CampaignSim Sim, BattlePlan Plan, TaskForce Desron) Battle()
    {
        CampaignSim sim = TestWorld.NewSim();
        var engagement = new Engagement { Id = 994, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(eastSea);
        sim.Orders.Sortie(desron);
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        desron.Position = GeoPoint.Offset(engagement.Point, 120, 40);
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        plan.Units.RemoveAll(u => u.FieldSortie);
        return (sim, plan, desron);
    }

    // A ship that fired more than its stock: only the stock is charged, and the rest is noted for the log, with ammunition the
    // campaign keeps none of aboard (0 in stock); countermeasures and a ship that fired within its stock aren't.
    public static void FiredBeyondStockIsNoted()
    {
        var (sim, plan, desron) = Battle();
        List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce == desron).ToList();
        Assert.True(ships.Count >= 2, $"two ships: {ships.Count}");
        BattleUnit coontz = ships[0], other = ships[1];
        coontz.Hull.Ammo.Clear();
        coontz.Hull.Ammo["ssm"] = 2;
        other.Hull.Ammo.Clear();
        other.Hull.Ammo["ssm"] = 8;
        var fired = new Dictionary<string, Dictionary<string, int>>
        {
            [coontz.Tag] = new Dictionary<string, int> { ["ssm"] = 6, ["torp"] = 3, ["chaff"] = 4 },
            [other.Tag] = new Dictionary<string, int> { ["ssm"] = 8 },
        };
        sim.Battles.Apply(plan, new HashSet<string>(), 1, fired);
        Assert.True(coontz.Hull.Ammo["ssm"] == 0 && other.Hull.Ammo["ssm"] == 0, $"the stock charged: {coontz.Hull.Ammo["ssm"]}, {other.Hull.Ammo["ssm"]}");
        Assert.True(plan.FiredBeyondStock.Count == 2, $"two lines: {string.Join("; ", plan.FiredBeyondStock)}");
        Assert.True(plan.FiredBeyondStock[0] == $"{coontz.Hull.Name} ({coontz.UnitIni}): 6 ssm fired, 2 in stock (4 not charged)", plan.FiredBeyondStock[0]);
        Assert.True(plan.FiredBeyondStock[1] == $"{coontz.Hull.Name} ({coontz.UnitIni}): 3 torp fired, 0 in stock (3 not charged)", plan.FiredBeyondStock[1]);
    }

    // What a ship brings into a battle beyond its campaign stock: each ammunition it has more of (none kept: 0 in stock), by
    // name; not one at or below its stock, nor countermeasures.
    public static void CarriedBeyondStockIsFound()
    {
        CampaignSim sim = TestWorld.NewSim();
        Hull ship = sim.State.TaskForces.First(t => t.Name == "DESRON 15").Ships[0];
        ship.Ammo.Clear();
        ship.Ammo["ssm"] = 2;
        ship.Ammo["sam"] = 40;
        ship.Ammo["shell"] = 600;
        ship.Ammo["mk46"] = 6;
        var carried = new Dictionary<string, int> { ["ssm"] = 8, ["sam"] = 40, ["shell"] = 640, ["mk46"] = 2, ["chaff"] = 10, ["torp"] = 6 };
        List<(string Ammo, int Carried, int Stock)> beyond = Logistics.CarriedBeyondStock(sim.Catalog, ship, carried);
        string text = string.Join(", ", beyond.Select(b => $"{b.Carried} {b.Ammo} ({b.Stock})"));
        Assert.True(text == "640 shell (600), 8 ssm (2), 6 torp (0)", text);
        ship.Ammo["ssm"] = 8;
        ship.Ammo["shell"] = 640;
        ship.Ammo["torp"] = 6;
        Assert.True(Logistics.CarriedBeyondStock(sim.Catalog, ship, carried).Count == 0, "none beyond a full stock");
    }
}
