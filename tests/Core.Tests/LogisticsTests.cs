using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class LogisticsTests
{
    private static TaskForce TaskForce(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);
    private static Squadron Squadron(CampaignSim sim, string name) => sim.State.Squadrons.First(s => s.Name == name);

    // Each ship is a named hull of its class, a group's leader the one it is named after; when the named hulls
    // run out, the class name with a number. Every ship starts full.
    public static void ShipsAreNamedHullsAndStartFull()
    {
        CampaignSim sim = TestWorld.NewSim();
        Hull carrier = TaskForce(sim, "CVBG Kitty Hawk").Ships[0];
        Assert.True(carrier.Name == "Kitty Hawk CV-63" && carrier.Variant == "Variant2", $"the carrier is Kitty Hawk, got {carrier.Name}");
        List<Hull> knoxes = sim.State.TaskForces.Where(t => t.SideId == "blue").SelectMany(t => t.Ships).Where(s => s.UnitIni == "usn_ff_knox_84").ToList();
        Assert.True(knoxes.Count == 3 && knoxes.Select(s => s.Name).Distinct().Count() == 3, $"three different Knox names: {string.Join(", ", knoxes.Select(s => s.Name))}");
        Assert.True(knoxes.Count(s => s.Variant == null) == 1, "two named hulls, the third without one");
        Assert.True(sim.State.TaskForces.SelectMany(t => t.Ships).All(s => s.Fuel == 1 && s.Ammo["sam"] == 40 && s.Ammo["ssm"] == 8), "all full");
    }

    // (0.23.1, port stocks halved) a naval base's and a port's weapons are Logistics.StockShare of what they add up to, their
    // campaign.json stores too; a depot's and an airfield's are whole: 200 torpedoes more in the stores of each bring Sasebo and
    // Keelung 100, Yokosuka (made a depot) and Kadena 200. Fuel isn't halved.
    public static void PortStocksAreHalved()
    {
        const int extra = 200;
        string[] bases = { "sasebo", "keelung", "yokosuka", "kadena" };
        CampaignSim plain = TestWorld.NewSim(c => c.Base("yokosuka").depot = true);
        CampaignSim more = TestWorld.NewSim(c =>
        {
            c.Base("yokosuka").depot = true;
            foreach (string id in bases)
                c.Base(id).stores["Torpedo"] = extra;
        });
        int Added(string id) => more.State.TargetOf(id).AmmoOf("Torpedo") - plain.State.TargetOf(id).AmmoOf("Torpedo");
        Assert.True(Added("sasebo") == extra * Logistics.StockShare && Added("keelung") == extra * Logistics.StockShare && Added("yokosuka") == extra && Added("kadena") == extra,
            string.Join(", ", bases.Select(id => $"{id} +{Added(id)}")));
        Assert.True(plain.State.TargetOf("keelung").ShipFuelT == 5000 && plain.State.TargetOf("sasebo").ShipFuelT >= 20000, "fuel whole");
        // (Production kept as before) what the depots make follows the whole stores, the halves taken off counted back in,
        // through a save.
        int basis = more.Supply.SideTarget("blue").AmmoOf("Torpedo") - plain.Supply.SideTarget("blue").AmmoOf("Torpedo");
        Assert.True(basis == bases.Length * extra, $"production on the whole stores ({basis} more torpedoes, not {bases.Length * extra})");
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(more.State, new CampaignSave.Header { Name = "Test", CampaignId = more.State.Definition.Id }), more.State.Definition, out _, out _);
        Assert.True(loaded.PortStockCut.Count == more.State.PortStockCut.Count && loaded.PortStockCut["sasebo"].AmmoOf("Torpedo") == more.State.PortStockCut["sasebo"].AmmoOf("Torpedo"),
            "what was taken off kept through a save");
    }

    // A naval base holds loads for the ships based there, a port only fuel, an air base weapons and fuel for
    // its aircraft.
    public static void BasesStartStocked()
    {
        CampaignSim sim = TestWorld.NewSim();
        BaseStock yokosuka = sim.State.TargetOf("yokosuka"), keelung = sim.State.TargetOf("keelung"), kadena = sim.State.TargetOf("kadena");
        // Every air base also holds a typical squadron of its side's stores (Logistics.BaselineAircraft).
        int floor = Logistics.TypicalSquadron(sim.State, sim.Catalog, "blue").AmmoOf("AirToAir");
        Assert.True(floor > 0 && sim.State.TargetOf("ching_chuan_kang").AmmoOf("AirToAir") == floor, $"an air base with no aircraft holds a squadron's missiles ({floor})");
        Assert.True(yokosuka.AmmoOf("SurfaceToAir") >= Logistics.StockShare * 7 * Logistics.HomeLoads * 40,
            $"Yokosuka: {Logistics.HomeLoads} loads for its 7 ships (halved: StockShare), got {yokosuka.AmmoOf("SurfaceToAir")} SAM");
        Assert.True(yokosuka.ShipFuelT > 20000, "Yokosuka has ship fuel");
        // (A port holds a load of each ship type of its nation too, 0.21: minor ports hold weapon stocks as well.)
        Assert.True(keelung.Ammo.Values.Sum() > 0 && keelung.AmmoOf("SurfaceToAir") < yokosuka.AmmoOf("SurfaceToAir") && keelung.ShipFuelT == 5000,
            $"Keelung (port): fuel, and weapons ({keelung.AmmoOf("SurfaceToAir")} SAM)");
        Assert.True(kadena.AmmoOf("AirToAir") == 12 * 4 * Logistics.SortiesPerLoadout + floor, $"Kadena: {Logistics.SortiesPerLoadout} sorties of AAM for its 12 F-15s, and the floor, got {kadena.AmmoOf("AirToAir")}");
        Assert.True(kadena.JetFuelT > 1000 && kadena.ShipFuelT == 0, "Kadena: aviation fuel");
        // At war's outbreak bases other than depots have a random 30-60 % of it (the test campaign has no depot).
        double keelungShare = Supply.StartShareOf(sim.State, "keelung"), kadenaShare = Supply.StartShareOf(sim.State, "kadena");
        Assert.True(Math.Abs(sim.State.StockOf("keelung").ShipFuelT - 5000 * keelungShare) < 0.01, $"Keelung has {keelungShare:P0} of its fuel on hand");
        Assert.True(sim.State.StockOf("kadena").AmmoOf("AirToAir") == (int)Math.Floor((12 * 4 * Logistics.SortiesPerLoadout + floor) * kadenaShare), $"Kadena {kadenaShare:P0} of its AAM");
        var shares = sim.State.Definition.bases.Select(b => Supply.StartShareOf(sim.State, b.id)).ToList();
        Assert.True(shares.All(s => s >= Supply.StartMin && s <= Supply.StartMax) && shares.Max() - shares.Min() > 0.15, $"shares {shares.Min():P0}-{shares.Max():P0}");
    }

    // At sea ships burn fuel over their endurance (nuclear ones none), with warnings; a dry ship makes the
    // task force limp at 5 kn.
    public static void ShipsBurnFuelAtSeaAndLimpWhenDry()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce enterprise = TaskForce(sim, "CVBG Enterprise");
        sim.Orders.Sortie(enterprise);
        sim.Logistics.Burn(enterprise, 2600);
        Assert.True(enterprise.Ships[0].Fuel == 1, "Enterprise (nuclear) burns nothing");
        Assert.True(enterprise.Ships.Any(s => s.Fuel < 0.5), "the conventional escorts are under half");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("fuel down to 50")), "warned at 50 %");
        sim.Logistics.Burn(enterprise, 2600);
        Assert.True(Logistics.OutOfFuel(enterprise) && enterprise.SpeedKnots == Logistics.LimpKnots, $"dry: limping, speed {enterprise.SpeedKnots}");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("out of fuel")), "told it is out of fuel");
    }

    // In a friendly port a task force refuels and rearms from the port's stocks, a share every hour; a port
    // without the weapons says so once.
    public static void ShipsRefuelAndRearmInPort()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = TaskForce(sim, "DESRON 15");
        BaseStock yokosuka = sim.State.StockOf("yokosuka");
        foreach (Hull ship in desron.Ships)
        {
            ship.Fuel = 0.2;
            ship.Ammo["ssm"] = 0;
        }
        double fuelBefore = yokosuka.ShipFuelT;
        int ssmBefore = yokosuka.AmmoOf("AntiShip");
        sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(desron.Ships.All(s => s.Fuel > 0.3 && s.Fuel < 0.35), $"refuelling an eighth an hour: {desron.Ships[0].Fuel:P0} after 1 h");
        Assert.True(desron.Ships.All(s => s.Ammo["ssm"] == 6), "rearming 6 missiles an hour");
        sim.Advance(sim.State.Now.AddHours(12));
        Assert.True(desron.Ships.All(s => s.Fuel == 1 && s.Ammo["ssm"] == 8), "full after 13 h");
        Assert.True(yokosuka.AmmoOf("AntiShip") == ssmBefore - 3 * 8, "the missiles came out of Yokosuka's stock");
        Assert.True(yokosuka.ShipFuelT < fuelBefore - 3 * 800 + 1, "and the fuel");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("DESRON 15 refuelled and rearmed at Yokosuka")), "told when done");

        // Keelung, a port out of surface-to-air missiles: fuel, no SAM.
        sim.State.StockOf("keelung").Ammo["SurfaceToAir"] = 0;
        desron.PortId = "keelung";
        desron.Position = new GeoPoint(25.15, 121.74);
        desron.Ships[0].Ammo["sam"] = 10;
        sim.Advance(sim.State.Now.AddHours(3));
        Assert.True(desron.Ships[0].Ammo["sam"] == 10, "no SAM at Keelung");
        Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith("Keelung can't fully supply DESRON 15")) == 1, "said once");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Keelung can't fully supply DESRON 15: no surface-to-air missiles")), "naming the class");
    }

    // Arming takes the loadout's weapons and fuel from the base, cancelling gives them back, a base short of
    // them refuses; weapons not fired go back into stock on landing.
    public static void AircraftArmFromTheirBase()
    {
        CampaignSim sim = TestWorld.NewSim();
        Squadron eagles = Squadron(sim, "18th TFW");
        BaseStock kadena = sim.State.StockOf("kadena");
        int aam = kadena.AmmoOf("AirToAir");
        double fuel = kadena.JetFuelT;

        PendingFlight pending = sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 4, "Eagle 1", launchWhenReady: false, out _);
        Assert.True(kadena.AmmoOf("AirToAir") == aam - 16 && System.Math.Abs(kadena.JetFuelT - (fuel - 24)) < 0.01, "4 aircraft: 16 AAM and 24 t taken");
        sim.Air.Cancel(pending);
        Assert.True(kadena.AmmoOf("AirToAir") == aam && System.Math.Abs(kadena.JetFuelT - fuel) < 0.01, "given back on cancel");

        kadena.Ammo["AirToAir"] = 6;
        Assert.True(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 1", false, out string refused) == null && refused.Contains("air-to-air missiles: 6 of 8"),
            $"short of missiles: {refused}");
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 1, "Eagle 1", false, out _));
        Assert.True(kadena.AmmoOf("AirToAir") == 2, "one aircraft armed with 4");
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight flight = sim.State.Flights.First(f => f.Name == "Eagle 1");
        Assert.True(flight.Weapons["aam"] == 4, "the flight carries them");
        flight.Weapons["aam"] = 3;
        sim.Air.UpdateFlight(flight, 0, 0, arrived: true);
        Assert.True(!sim.State.Flights.Contains(flight) && kadena.AmmoOf("AirToAir") == 5, "landed: the 3 not fired back in stock");
    }

    // A battle spends real rounds: survivors have what they fired less aboard (weapons they don't carry are
    // ignored); airfield aircraft spend what they fired from their field's stock.
    public static void BattlesSpendRealRounds()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce tarawa = TaskForce(sim, "ARG Tarawa");
        Squadron eagles = Squadron(sim, "18th TFW");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 998, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        BaseStock kadena = sim.State.StockOf("kadena");
        int aam = kadena.AmmoOf("AirToAir");

        List<BattleUnit> ships = plan.Units.Where(u => u.TaskForce == tarawa).ToList();
        List<BattleUnit> eaglesUp = plan.Units.Where(u => u.Squadron == eagles).ToList();
        var fired = new Dictionary<string, Dictionary<string, int>>
        {
            [ships[0].Tag] = new Dictionary<string, int> { ["sam"] = 10, ["ssm"] = 4, ["shell"] = 50 },
            [ships[1].Tag] = new Dictionary<string, int> { ["other_missile"] = 3 },
            [eaglesUp[0].Tag] = new Dictionary<string, int> { ["aam"] = 3 },
        };
        sim.Battles.Apply(plan, new HashSet<string> { eaglesUp[1].Tag }, 1, fired);

        Assert.True(ships[0].Hull.Ammo["sam"] == 30 && ships[0].Hull.Ammo["ssm"] == 4 && ships[0].Hull.Ammo["shell"] == 550, "the leader fired 10 SAM, 4 SSM, 50 shells");
        Assert.True(ships[1].Hull.Ammo["sam"] == 40, "rounds of a weapon the ship doesn't carry change nothing");
        Assert.True(kadena.AmmoOf("AirToAir") == aam - 8 + 1, $"two F-15s armed (8 AAM), one lost, the other brought 1 back: {kadena.AmmoOf("AirToAir")}");
        Assert.True(sim.State.Messages.Any(m => m.Text == "Our ships fired 10 sam, 4 ssm."), "the player is told what the ships fired");
    }

    // A task force coming into port is supplied once berthed (2 h); the estimate counts the berthing too.
    public static void SupplyStartsOnceBerthed()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = TaskForce(sim, "DESRON 15");
        foreach (Hull ship in desron.Ships)
            ship.Fuel = 0.5;
        desron.InPortSince = sim.State.Now;
        Assert.True(System.Math.Abs(sim.Logistics.HoursToSupply(desron) - (2 + 4)) < 0.01, $"2 h to berth and 4 h to refuel: {sim.Logistics.HoursToSupply(desron)}");
        sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(desron.Ships.All(s => s.Fuel == 0.5), "nothing while berthing");
        sim.Advance(sim.State.Now.AddHours(2));
        Assert.True(desron.Ships.All(s => s.Fuel > 0.5), "supplied once berthed");
    }

    // ((1.0.3, B7; players: "the resupply timer shows 4 h for every fleet", a second group in a short port stayed at 0 %) A short port's stock
    // goes to its groups pro rata to what each would take in the hour, not first come takes all; a group waiting on a class the port has none
    // of reads so instead of its hours.
    public static void AShortPortSharesItsStockAndSaysWhatItWaitsFor()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = TaskForce(sim, "DESRON 15");
        var second = new TaskForce { Id = sim.State.NextId(), Name = "DESRON 16", SideId = desron.SideId, Nation = desron.Nation, PortId = desron.PortId,
                                     Position = desron.Position, InPortSince = desron.InPortSince };
        Hull moved = desron.Ships.Last();
        desron.Ships.Remove(moved);
        second.Ships.Add(moved);
        sim.State.TaskForces.Add(second);
        foreach (Hull ship in desron.Ships.Concat(second.Ships))
            ship.Ammo["ssm"] = 0;
        BaseStock yokosuka = sim.State.StockOf(desron.PortId);
        yokosuka.Ammo["AntiShip"] = 6;
        Assert.True(desron.Ships.Count == 2 && second.Ships.Count == 1, "(two ships and one)");
        sim.Advance(sim.State.Now.AddHours(1));
        int first = desron.Ships.Sum(s => s.Ammo["ssm"]), other = second.Ships.Sum(s => s.Ammo["ssm"]);
        // (They would take 12 and 6 in the hour; 6 in stock: 4 and 2.)
        Assert.True(first == 4 && other == 2 && yokosuka.AmmoOf("AntiShip") == 0, $"pro rata: {first} and {other}, {yokosuka.AmmoOf("AntiShip")} left");

        // None left: it reads what it waits for, not hours.
        string waiting = sim.Logistics.WaitingFor(second);
        Assert.True(waiting != null && waiting.Contains("anti-ship") && sim.Logistics.HoursToSupply(second) > 0, $"waiting for: {waiting}");
        string state = sim.Logistics.SupplyState(second);
        Assert.True(state == $"waiting for stock (no {waiting})" && BaseScreenList.GroupLine(1, sim.Logistics.HoursToSupply(second), 0, null, state) == $"1 ship · {state}",
                    $"the base's card line: {state}");
        // (Fuel still flowing: its hours said too.)
        moved.Fuel = 0.5;
        string both = sim.Logistics.SupplyState(second);
        Assert.True(both.StartsWith("supplying, about ", StringComparison.Ordinal) && both.EndsWith($" h more; waiting for stock (no {waiting})", StringComparison.Ordinal), both);
        moved.Fuel = 1;
        yokosuka.Ammo["AntiShip"] = 100;
        Assert.True(sim.Logistics.WaitingFor(second) == null && sim.Logistics.SupplyState(second).StartsWith("supplying, about ", StringComparison.Ordinal), "stock back: supplying again");
    }

    // ((1.0.3, B7: a carrier group listed first took the next group's share for its wing) A carrier group (listed first)
    // and a destroyer group in one port short of anti-ship missiles: the destroyers get their share of what the ships would take, whatever
    // the carrier's aircraft magazine lacks (it draws after every group's ships).
    public static void ACarriersWingDoesNotTakeAnotherGroupsShare()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce cvbg = TaskForce(sim, "CVBG Kitty Hawk"), desron = TaskForce(sim, "DESRON 15");
        Assert.True(cvbg.PortId == desron.PortId && sim.State.TaskForces.IndexOf(cvbg) < sim.State.TaskForces.IndexOf(desron), "(one port, the carrier group first)");
        int Want(TaskForce g) => g.Ships.Sum(s => Math.Min(Logistics.FullLoad(sim.Catalog.Ship(s.UnitIni), s).TryGetValue("ssm", out int n) ? n : 0, Logistics.HeavyRoundsPerHour));
        foreach (Hull ship in cvbg.Ships.Concat(desron.Ships))
        {
            if (ship.Ammo.ContainsKey("ssm"))
                ship.Ammo["ssm"] = 0;
            if (ship.Wing != null)
                ship.Wing.Points = 0;
        }
        BaseStock yokosuka = sim.State.StockOf(desron.PortId);
        const int have = 7;
        yokosuka.Ammo["AntiShip"] = have;
        int wantD = Want(desron), wantC = Want(cvbg);
        Assert.True(wantD > 0, $"(the destroyers want {wantD}, the carrier group's ships {wantC})");
        sim.Advance(sim.State.Now.AddHours(1));
        int got = desron.Ships.Sum(s => Logistics.Aboard(s, "ssm"));
        int floor = (int)Math.Floor((double)have * wantD / (wantD + wantC));
        Assert.True(got >= Math.Min(floor, wantD) && got <= floor + 1, $"the destroyers' share: {got} (of {have}; {wantD} against {wantC})");
    }

    // ((1.0.3, B7) Fuel in a short port: shared in proportion to what each group would take in the hour.
    public static void AShortPortSharesItsFuel()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce desron = TaskForce(sim, "DESRON 15");
        var second = new TaskForce { Id = sim.State.NextId(), Name = "DESRON 16", SideId = desron.SideId, Nation = desron.Nation, PortId = desron.PortId,
                                     Position = desron.Position, InPortSince = desron.InPortSince };
        Hull moved = desron.Ships.Last();
        desron.Ships.Remove(moved);
        second.Ships.Add(moved);
        sim.State.TaskForces.Add(second);
        foreach (Hull ship in desron.Ships.Concat(second.Ships))
            ship.Fuel = 0.2;
        double Want(TaskForce g) => g.Ships.Sum(s => sim.Catalog.Ship(s.UnitIni).FuelT / Logistics.RefuelHours);
        double Tonnes(TaskForce g) => g.Ships.Sum(s => s.Fuel * sim.Catalog.Ship(s.UnitIni).FuelT);
        double wantD = Want(desron), wantS = Want(second), beforeD = Tonnes(desron), beforeS = Tonnes(second);
        BaseStock yokosuka = sim.State.StockOf(desron.PortId);
        yokosuka.ShipFuelT = (wantD + wantS) / 3;
        sim.Advance(sim.State.Now.AddHours(1));
        double gotD = Tonnes(desron) - beforeD, gotS = Tonnes(second) - beforeS;
        Assert.True(Math.Abs(gotD - (wantD + wantS) / 3 * wantD / (wantD + wantS)) < 0.5 && Math.Abs(gotS - (wantD + wantS) / 3 * wantS / (wantD + wantS)) < 0.5,
                    $"pro rata: {gotD:0.0} t and {gotS:0.0} t of {(wantD + wantS) / 3:0.0} (wanting {wantD:0.0} and {wantS:0.0})");
    }

    // Weapons count equally for how armed a ship is, and shells don't hide missiles.
    public static void AmmunitionLevelLooksAtTheWeapons()
    {
        CampaignSim sim = TestWorld.NewSim();
        Hull ship = TaskForce(sim, "DESRON 15").Ships[0];
        ship.Ammo["shell"] = 0;
        Assert.True(sim.Logistics.AmmoLevel(ship) == 1, "no shells: still fully armed with missiles");
        ship.Ammo["ssm"] = 4;
        Assert.True(System.Math.Abs(sim.Logistics.AmmoLevel(ship) - 0.75) < 1e-9, $"half the SSM, all the SAM: 75 %, got {sim.Logistics.AmmoLevel(ship):P0}");
    }
}
