using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.22, batch 3b part 2) Replenishment ships (take from a base's
// stockpile, give to fleets at sea like merge/follow; the player manages everything; fuel and ammo, player only): Sim/Replenishment.
internal static class ReplenishmentTests
{
    private const string Sacramento = "usn_aoe_sacramento";

    private static CampaignSim Sim() =>
        TestWorld.NewSim(c => c.replenishment[Sacramento] = new ReplenishmentDefinition { fuelT = 3000, ammoT = 60 });

    // A group of one replenishment ship, in port at `port` (berthed) or at sea at `at`.
    private static TaskForce Oiler(CampaignSim sim, string port = null, GeoPoint? at = null)
    {
        var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = Sacramento, Name = "Sacramento AOE-1" };
        Logistics.Fill(hull, sim.Catalog.Ship(hull.UnitIni));
        var group = new TaskForce
        {
            Id = sim.State.NextId(), Name = "TG Sacramento", SideId = "blue", Nation = "US", PortId = port,
            Position = at ?? sim.State.Position(sim.State.Base(port)), InPortSince = sim.State.Now.AddHours(-6),
        };
        group.Ships.Add(hull);
        group.SpeedKnots = Logistics.SpeedOf(group, sim.Catalog);
        sim.State.TaskForces.Add(group);
        return group;
    }

    // In port it loads from the stock, LoadTPerHour of fuel an hour and weapons in the port's mix, up to its load, never taking
    // the stock below half of what the base should hold.
    public static void ReplenishmentShipsLoadInPort()
    {
        // (Yokosuka as full as it should be, as a depot is: the fixture's opens at a third.)
        void Stocked(CampaignSim s)
        {
            BaseStock full = s.State.TargetOf("yokosuka"), held = s.State.StockOf("yokosuka");
            held.Clear();
            held.Add(full);
        }
        CampaignSim sim = Sim();
        Stocked(sim);
        TaskForce group = Oiler(sim, "yokosuka");
        Hull ship = group.Ships[0];
        BaseStock stock = sim.State.StockOf("yokosuka"), target = sim.State.TargetOf("yokosuka");
        Replenishment.Load(sim.State, group);
        Assert.True(Math.Abs(ship.Cargo.ShipFuelT - Replenishment.LoadTPerHour) < 1e-6 && Replenishment.AmmoTonnes(ship.Cargo) > 0 && Replenishment.AmmoTonnes(ship.Cargo) <= 60 + 1e-6,
            $"an hour: {Replenishment.Describe(ship.Cargo, null)}");
        for (int hour = 0; hour < 4; hour++)
            Replenishment.Load(sim.State, group);
        Assert.True(Math.Abs(ship.Cargo.ShipFuelT - 3000) < 1e-6, "full: its 3,000 t of fuel");
        // A port with little to spare: never below half what it should hold.
        CampaignSim poor = Sim();
        TaskForce other = Oiler(poor, "yokosuka");
        BaseStock low = poor.State.StockOf("yokosuka"), should = poor.State.TargetOf("yokosuka");
        low.ShipFuelT = Replenishment.ReserveShare * should.ShipFuelT + 400;
        foreach (string key in low.Ammo.Keys.ToList())
            low.Ammo[key] = (int)Math.Ceiling(Replenishment.ReserveShare * should.AmmoOf(key));
        var (loaded, done) = Replenishment.Load(poor.State, other);
        Assert.True(loaded && Math.Abs(other.Ships[0].Cargo.ShipFuelT - 400) < 1e-6 && Replenishment.AmmoTonnes(other.Ships[0].Cargo) == 0 && done.Count == 1,
            $"only what is above half: {Replenishment.Describe(other.Ships[0].Cargo, null)}");
        Assert.True(low.ShipFuelT >= Replenishment.ReserveShare * should.ShipFuelT - 1e-6, "the port keeps its half");
        // Through the simulation's hours, told once loaded.
        CampaignSim run = Sim();
        Stocked(run);
        TaskForce berthed = Oiler(run, "yokosuka");
        run.State.AiSides.Clear();
        run.Advance(run.State.Now.AddHours(5));
        Assert.True(berthed.Ships[0].Cargo.ShipFuelT >= 3000 - 1e-6 && run.State.Feed.Any(m => m.Text.Contains("Sacramento AOE-1 loaded at Yokosuka")), "loaded hour by hour, told");
    }

    // At sea, Replenish another group of ours: it keeps alongside (Missions.AlongsideNm) and its load gives the other's ships what
    // they lack each hour, as a port would; done, told, and it holds there. Refused without a replenishment ship or with nothing
    // aboard.
    public static void ReplenishingAGroupAtSea()
    {
        CampaignSim sim = Sim();
        sim.State.AiSides.Clear();
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        var at = new GeoPoint(34.0, 141.5);
        desron.Position = at;
        desron.Route.Clear();
        desron.DestinationPortId = null;
        foreach (Hull ship in desron.Ships)
        {
            ship.Fuel = 0.4;
            ship.Ammo["ssm"] = 0;
        }
        TaskForce oiler = Oiler(sim, at: GeoPoint.Offset(at, 90, 3));
        Assert.True(sim.Missions.Replenish(oiler, desron)?.Contains("carry nothing") == true, "nothing aboard: refused");
        Assert.True(sim.Missions.Replenish(desron, oiler)?.Contains("no replenishment ship") == true, "no replenishment ship: refused");
        oiler.Ships[0].Cargo = new BaseStock { ShipFuelT = 3000 };
        oiler.Ships[0].Cargo.Add("AntiShip", 50);
        // (0.22 R4: any replenishment ship at sea replenishes them: a submarine group too, refused before;
        // RoundFourTests.SubmarinesAreReplenishedAtSea.)
        TaskForce boats = sim.State.TaskForces.First(t => t.Name == "Submarine Flotilla 1");
        sim.Orders.Sortie(boats);
        boats.Position = GeoPoint.Offset(at, 180, 10);
        Assert.True(sim.Missions.Replenish(oiler, boats) == null, "submarines too");
        Assert.True(sim.Missions.Replenish(oiler, desron) == null && oiler.Mission?.Kind == MissionKind.Replenish, "under way");
        double fuel = desron.Ships.Min(s => s.Fuel);
        sim.Advance(sim.State.Now.AddHours(1));
        sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(GeoPoint.DistanceNm(oiler.Position, desron.Position) <= Missions.MeetNm && desron.Ships.Min(s => s.Fuel) > fuel && oiler.Ships[0].Cargo.ShipFuelT < 3000,
            $"alongside ({GeoPoint.DistanceNm(oiler.Position, desron.Position):0.0} nm), fuel given ({desron.Ships.Min(s => s.Fuel):P0})");
        for (int hour = 0; hour < 12 && oiler.Mission != null; hour++)
            sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(oiler.Mission == null && desron.Ships.All(s => s.Fuel >= 0.999 && Logistics.Aboard(s, "ssm") == 8), "done: refuelled and rearmed");
        Assert.True(oiler.Ships[0].Cargo.AmmoOf("AntiShip") == 50 - 8 * desron.Ships.Count && oiler.Route.Count == 0, "from its load; holding");
        Assert.True(sim.State.Feed.Any(m => m.Text.Contains("TG Sacramento has replenished DESRON 15")), "told");
    }

    // (Player only) The real campaign sells them to blue alone, tiers 0 and 1. ((Rework P2) The AI orders nothing: its wish's
    // half of this test went with its orders.)
    public static void ReplenishmentShipsAreThePlayers()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var ships = new[] { "usn_aoe_sacramento", "usn_ao_t2", "usn_ae_kilauea" };
        Assert.True(ships.All(s => real.replenishment.ContainsKey(s) && real.catalogue.Any(e => e.unit == s && e.side == "blue" && e.tier <= 1)), "blue's, tier 0 or 1");
        Assert.True(!real.catalogue.Any(e => e.side == "red" && real.replenishment.ContainsKey(e.unit)), "none for red");
        Assert.True(real.replenishment["usn_aoe_sacramento"].fuelT > 0 && real.replenishment["usn_aoe_sacramento"].ammoT > 0
                    && real.replenishment["usn_ao_t2"].ammoT == 0 && real.replenishment["usn_ae_kilauea"].fuelT == 0, "the AOE both, the AO fuel, the AE weapons");
    }
}
