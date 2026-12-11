using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Battle damage carried over (0.17): kept on the ship, slower, weaker in its next battle, repaired in port.
internal static class DamageTests
{
    // A battle plan of DESRON 15 at sea against the East Sea Fleet flotilla.
    private static (CampaignSim Sim, BattlePlan Plan, TaskForce Desron) Battle()
    {
        CampaignSim sim = TestWorld.NewSim();
        var engagement = new Engagement { Id = 993, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(eastSea);
        sim.Orders.Sortie(desron);
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        desron.Position = GeoPoint.Offset(engagement.Point, 120, 40);
        var deployment = new Deployment();
        deployment.TaskForces.Add(desron);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        // (0.22 R4: the ships against each other, without the enemy fields' sorties within reach, Battles.EnemySorties.)
        plan.Units.RemoveAll(u => u.FieldSortie);
        return (sim, plan, desron);
    }

    // A ship hit but afloat keeps what it took, is told of, and slows its task force; a later battle's figure replaces it.
    public static void DamageIsKeptAndSlows()
    {
        var (sim, plan, desron) = Battle();
        double before = desron.SpeedKnots;
        BattleUnit ship = plan.Units.First(u => u.TaskForce == desron);
        sim.Battles.Apply(plan, new HashSet<string>(), 1, damage: new Dictionary<string, double> { [ship.Tag] = 0.4 });
        Assert.True(System.Math.Abs(ship.Hull.Damage - 0.4) < 1e-9, $"kept: {ship.Hull.Damage}");
        Assert.True(desron.SpeedKnots < before && System.Math.Abs(desron.SpeedKnots - before * Logistics.DamagedSpeed(0.4)) < 0.01,
            $"slower: {before:0.0} kn to {desron.SpeedKnots:0.0}");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("Damaged in the battle") && m.Text.Contains(ship.Hull.Name)), "told");
    }

    // In port, once berthed, it is repaired: faster at a naval base than at another port; speed back when it is done.
    public static void RepairsInPort()
    {
        foreach (bool navalBase in new[] { true, false })
        {
            CampaignSim sim = TestWorld.NewSim();
            TaskForce taskForce = sim.State.TaskForces.First(t => t.SideId == "blue" && !t.AtSea && t.Convoy == null
                && sim.State.Base(t.PortId).kind == BaseKind.NavalBase);
            if (!navalBase)
            {
                // Moved to one of our ports that isn't a naval base.
                BaseDefinition port = sim.State.Definition.bases.First(b => b.kind == BaseKind.Port && sim.State.OwnerOf(b.id) == "blue");
                taskForce.PortId = port.id;
                taskForce.Position = sim.State.Position(port);
                taskForce.InPortSince = sim.State.Now;
            }
            double full = taskForce.SpeedKnots;
            Hull ship = taskForce.Ships[0];
            ship.Damage = 0.5;
            taskForce.SpeedKnots = Logistics.SpeedOf(taskForce, sim.Catalog);
            double expected = sim.Logistics.HoursToRepair(taskForce);
            sim.Advance(sim.State.Now.AddHours(24));
            double perDay = navalBase ? Logistics.RepairPerDayNavalBase : Logistics.RepairPerDayPort;
            Assert.True(ship.Damage < 0.5 && ship.Damage > 0.5 - perDay - 1e-6, $"{(navalBase ? "naval base" : "port")}: {ship.Damage:0.00} after a day");
            Assert.True(expected > 24 && expected < 0.5 / perDay * 24 + 3, $"repairs about {expected:0} h");
            sim.Advance(sim.State.Now.AddDays(10));
            Assert.True(ship.Damage == 0 && System.Math.Abs(taskForce.SpeedKnots - full) < 0.01, $"repaired, {taskForce.SpeedKnots:0.0} kn again");
        }
    }

    // A damaged ship comes into its next battle damaged: in auto-resolve it sinks more often, and its rating is lower.
    public static void DamagedShipsAreWeaker()
    {
        var (sim, plan, desron) = Battle();
        List<BattleUnit> ours = plan.Units.Where(u => u.TaskForce == desron).ToList();
        int Sunk()
        {
            int n = 0;
            for (int seed = 0; seed < 40; seed++)
                // ((0.26, auto-resolve step 7) Fighting to the end: at 80 % they would retire after the first band (a damaged ship alone).)
                n += ours.Count(u => AutoResolve.Resolve(plan, sim.Catalog, seed, fightToEnd: true).Destroyed.Contains(u.Tag));
            return n;
        }
        int whole = Sunk();
        int rating = AutoResolve.RatingOf(sim.Catalog, ours[0]).Asuw;
        foreach (BattleUnit unit in ours)
            unit.Hull.Damage = 0.8;
        int damaged = Sunk();
        Assert.True(damaged > whole, $"sunk over 40 battles: {damaged} damaged, {whole} whole");
        // ((0.26, own ratings) Damage lowers no rating: what it costs is the exchange's.)
        Assert.True(AutoResolve.RatingOf(sim.Catalog, ours[0]).Asuw == rating, "and it rates the same");
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, sim.Catalog, 1);
        Assert.True(outcome.Damage.Where(d => ours.Any(u => u.Tag == d.Key)).All(d => d.Value >= 0.8 - 1e-9), "what it took adds to what it had");
    }

    // A battle fought, then left: the damage read back from the game is what the campaign keeps; the part auto-resolved
    // starts from it.
    public static void PlayedBattleDamageIsKept()
    {
        var (sim, plan, desron) = Battle();
        BattleUnit ship = plan.Units.First(u => u.TaskForce == desron);
        Dictionary<string, GeoPoint> alive = plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        BattleExit.Result result = BattleExit.Leave(sim, plan, new BattleExit.Readback { Hours = 1.0, Alive = alive, Damage = new Dictionary<string, double> { [ship.Tag] = 0.3 } });
        // (An hour in, the enemy far off: nothing auto-resolved.)
        Assert.True(result.Settled == null && System.Math.Abs(ship.Hull.Damage - 0.3) < 1e-9, $"kept: {ship.Hull.Damage:0.00}");
        // Left early instead, the rest auto-resolved starts from it: at least that much. (0.23: the ship is in reach of the enemy,
        // about 100 nm off, so it fights on. ((1.0.1 package 5, item 18: "2. Only what's close fights on") Only within 40 nm now: the enemy
        // put 30 nm from it.)
        foreach (BattleUnit unit in plan.Units.Where(u => u.Hull != null))
            unit.Hull.Damage = 0;
        Dictionary<string, GeoPoint> near = plan.Units.ToDictionary(u => u.Tag, u => u.SideId == ship.SideId ? u.Position : GeoPoint.Offset(ship.Position, 90, 30));
        var early6 = new BattleExit.Readback { Hours = 0.1, Alive = near, Damage = new Dictionary<string, double> { [ship.Tag] = 0.3 } };
        Assert.True(BattleExit.Verdict(plan, early6).Groups.Any(g => g.Ours.Contains(ship.Tag)), "(the ship fights on)");
        BattleExit.Result early = BattleExit.Settle(plan, early6, sim.Catalog);
        Assert.True(early.Settled != null && (early.Destroyed.Contains(ship.Tag) || early.Damage[ship.Tag] >= 0.3 - 1e-9),
            $"the rest settled from it ({(early.Destroyed.Contains(ship.Tag) ? "sunk" : early.Damage[ship.Tag].ToString("0.00"))})");
    }
}
