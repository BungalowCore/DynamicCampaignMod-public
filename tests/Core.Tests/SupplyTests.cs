using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

internal static class SupplyTests
{
    // The test campaign with Yokosuka as Blue's depot and no Red forces at sea (no contacts on the way).
    // (The frozen campaign has no depots or airfield ports: they are set here.)
    private static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.Base("yokosuka").depot = true;
            campaign.Base("kadena").port = "white_beach";
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        return sim;
    }

    private static void Empty(BaseStock stock)
    {
        foreach (string ammo in stock.Ammo.Keys.ToList())
            stock.Ammo[ammo] = 0;
        stock.ShipFuelT = stock.JetFuelT = 0;
    }

    private static TaskForce ConvoyTo(CampaignSim sim, string baseId) =>
        sim.State.TaskForces.FirstOrDefault(t => t.Convoy != null && t.Convoy.ToBaseId == baseId);

    // (Rework N2) A base short of its target is supplied over its lane, out of the depot's stock; no convoy sails; a base with enough
    // gets nothing.
    public static void ShortBaseIsSuppliedOverItsLane()
    {
        CampaignSim sim = World();
        Empty(sim.State.StockOf("guam"));
        Empty(sim.State.StockOf("sasebo"));
        sim.State.StockOf("sasebo").Add(sim.State.TargetOf("sasebo"));
        BaseStock depot = sim.State.StockOf("yokosuka");
        double depotFuel = depot.ShipFuelT, sasebo = sim.State.StockOf("sasebo").ShipFuelT;
        sim.Advance(sim.State.Now.AddHours(LaneFlow.IntervalMaxHours * 2 + 0.1));

        Assert.True(sim.State.StockOf("guam").ShipFuelT > 0 && depot.ShipFuelT < depotFuel, $"Guam supplied from Yokosuka ({sim.State.StockOf("guam").ShipFuelT:0} t)");
        Assert.True(ConvoyTo(sim, "guam") == null, "no convoy sails");
        Assert.True(sim.State.StockOf("sasebo").ShipFuelT <= sasebo + 1, "Sasebo has what it should: nothing more");
    }

    // A named convoy (a test's: Sail) sails there and unloads, then sails home and stands down at its depot (rework N2): its merchants'
    // tonnage back in the pool (each merchant 2 % of the side's need), its frigate gone with it (no reserve at the depot, no loss logged), and
    // the next convoy formed there sails with a new one.
    public static void ConvoyDeliversAndStandsDownAtHome()
    {
        CampaignSim sim = WorldWithConvoys();
        Empty(sim.State.StockOf("guam"));
        double pool = sim.Flow.TonnageOf("blue");
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        double took = Math.Min(pool, Supply.MerchantsPerConvoy * LaneFlow.MerchantShare * sim.Flow.NeedOf("blue"));
        Assert.True(took > 0 && Math.Abs(convoy.Convoy.PoolT - took) < 1e-6 && Math.Abs(sim.Flow.TonnageOf("blue") - (pool - took)) < 1, $"its merchants' tonnage out of the pool, as much as it has ({took:0} t)");
        int frigate = convoy.Convoy.EscortId;
        Assert.True(frigate != 0, "(sailed with its frigate)");
        for (int i = 0; i < 40 && convoy.Convoy.Phase == ConvoyPhase.Outbound; i++)
            sim.Advance(sim.State.Now.AddHours(6));
        Assert.True(sim.State.StockOf("guam").ShipFuelT >= 9000 * 0.99, $"Guam has the fuel: {sim.State.StockOf("guam").ShipFuelT:0} t");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("arrived at Apra Harbor")), "reported");
        Assert.True(convoy.Convoy.Phase == ConvoyPhase.Returning && convoy.Convoy.Cargo.IsEmpty && sim.State.TaskForces.Contains(convoy), "on its way home, empty");
        double before = sim.Flow.TonnageOf("blue");
        for (int i = 0; i < 40 && sim.State.TaskForces.Contains(convoy); i++)
            sim.Advance(sim.State.Now.AddHours(6));
        Assert.True(!sim.State.TaskForces.Contains(convoy), "stood down at home");
        Assert.True(sim.Flow.TonnageOf("blue") >= Math.Min(sim.Flow.NeedOf("blue"), before + took) - 1, "its merchants back in the pool (what it took)");
        Assert.True(sim.State.DepotEscorts.Count == 0 && !sim.State.Log.Losses.Any(e => e.UnitKey == CampaignLogs.KeyOf(new Hull { Id = frigate })), "its frigate gone with it, no loss logged");
        TaskForce next = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 1000 });
        Assert.True(next.Convoy.EscortId != 0 && next.Convoy.EscortId != frigate, "the next convoy sails with a new frigate");
    }

    // Merchants sunk on the way take their share of the cargo down.
    public static void SunkMerchantsLoseTheirCargo()
    {
        CampaignSim sim = World();
        var cargo = new BaseStock { ShipFuelT = 9000 };
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), cargo);
        int ships = convoy.Ships.Count;
        convoy.Ships.RemoveAt(0);
        double before = sim.State.StockOf("guam").ShipFuelT;
        convoy.PortId = "guam";
        sim.Advance(sim.State.Now.AddMinutes(1));
        double got = sim.State.StockOf("guam").ShipFuelT - before;
        Assert.InRange(got, 9000.0 * (ships - 1) / ships - 1, 9000.0 * (ships - 1) / ships + 1, "fuel that arrived");
    }

    // Depots make a share of their side's needs each day, up to a cap. (Every base filled to its target first,
    // so no convoy draws on the depot meanwhile.)
    public static void DepotsProduceEveryDay()
    {
        CampaignSim sim = World();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => !b.depot))
        {
            BaseStock stock = sim.State.StockOf(b.id);
            Empty(stock);
            stock.Add(sim.State.TargetOf(b.id));
        }
        BaseStock depot = sim.State.StockOf("yokosuka");
        // ((Rework N2) The depots open full: drawn down to their own target, so the day's output shows.)
        depot.ShipFuelT = sim.State.TargetOf("yokosuka").ShipFuelT;
        double fuel = depot.ShipFuelT;
        BaseStock side = sim.Supply.SideTarget("blue");
        sim.Advance(sim.State.Now.Date.AddDays(1).AddMinutes(1));
        Assert.InRange(depot.ShipFuelT - fuel, side.ShipFuelT * Supply.DepotShare * 0.99, side.ShipFuelT * Supply.DepotShare * 1.01, "a day's fuel");
        for (int d = 2; d < 40; d++)
            sim.Advance(sim.State.Now.Date.AddDays(1).AddMinutes(1));
        double cap = sim.State.TargetOf("yokosuka").ShipFuelT + side.ShipFuelT * Supply.DepotShare * Supply.DepotDays;
        Assert.True(depot.ShipFuelT <= cap + 1, $"no more than {cap:0} t kept ({depot.ShipFuelT:0})");
    }

    // An airfield takes what it lacks from its port, a share of its target an hour.
    public static void AirfieldsDrawFromTheirPort()
    {
        CampaignSim sim = World();
        BaseStock kadena = sim.State.StockOf("kadena"), port = sim.State.StockOf("white_beach");
        double target = sim.State.TargetOf("kadena").JetFuelT;
        kadena.JetFuelT = 0;
        port.JetFuelT = 10000;
        sim.Advance(sim.State.Now.AddHours(1.1));
        Assert.InRange(kadena.JetFuelT, target * Supply.AirfieldShare * 0.99, target * Supply.AirfieldShare * 2.01, "an hour or two of drawing");
        Assert.True(port.JetFuelT < 10000, "taken from the port");
    }

    // The test world with US convoys (merchants and a Knox as escort); Red's by China fall back to Soviet merchants.
    private static CampaignSim WorldWithConvoys()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.Base("yokosuka").depot = true;
            campaign.Base("shanghai").depot = true;
            campaign.convoys.merchants["US"] = new List<string> { "civ_ms_freighter_a" };
            campaign.convoys.merchants["Soviet"] = new List<string> { "civ_ms_murom" };
            campaign.convoys.escorts["US"] = "usn_ff_knox_84";
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red");
        return sim;
    }

    // Merchants sail under their side's flag, in columns, with a frigate ahead; the escort isn't counted as cargo.
    public static void ConvoysSailUnderTheirFlagWithAnEscort()
    {
        CampaignSim sim = WorldWithConvoys();
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        Hull escort = convoy.Ships.Single(s => s.Id == convoy.Convoy.EscortId);
        Assert.True(escort.UnitIni == "usn_ff_knox_84" && !string.IsNullOrEmpty(escort.Name) && escort.Ammo["sam"] == 40, $"a named, armed Knox as escort: {escort.Name}");
        Assert.True(convoy.Stations[escort.Id].Ahead == Supply.EscortAheadNm, "ahead of the convoy");
        List<Hull> merchants = convoy.Convoy.Merchants(convoy).ToList();
        Assert.True(merchants.Count == convoy.Convoy.Ships && merchants.All(m => m.UnitIni == "civ_ms_freighter_a" && (m.Variant == "Default" || m.Variant == "Variant2" || m.Variant == "Variant4")), "US merchants under the US flag");
        convoy.Ships.Remove(escort);
        Assert.True(convoy.Convoy.Surviving(convoy) == 1, "losing the escort loses no cargo");
        TaskForce red = sim.Supply.Sail("red", sim.State.Definition.Base("shanghai"), sim.State.Definition.Base("zhoushan"), new BaseStock { ShipFuelT = 3000 });
        Assert.True(red.Ships.All(m => m.UnitIni == "civ_ms_murom" && m.Variant == "Variant1") && red.Convoy.EscortId == 0, "China's convoys: Soviet merchants, no escort defined");
    }

    // Two convoys make no contact; a convoy and a warship do.
    public static void ConvoysDontMeetConvoys()
    {
        CampaignSim sim = WorldWithConvoys();
        TaskForce blue = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        TaskForce red = sim.Supply.Sail("red", sim.State.Definition.Base("shanghai"), sim.State.Definition.Base("zhoushan"), new BaseStock { ShipFuelT = 3000 });
        red.Position = GeoPoint.Offset(blue.Position, 180, 20);
        Assert.True(sim.Battles.Detect() == null, "no contact between convoys");
        red.Convoy = null;
        Assert.True(sim.Battles.Detect() != null, "a warship makes contact");
    }

    // Aircraft that rebase take their base's stores target along: a flight of F-15s staying at Ching Chuan Kang (no
    // aircraft, so it wanted nothing) makes it want their weapons, Kadena wants that much less, and a convoy brings them.
    public static void SupplyFollowsRebasedAircraft()
    {
        CampaignSim sim = World();
        // Every other base full, so Ching Chuan Kang is the one short.
        foreach (var b in sim.State.Definition.bases.Where(b => !b.depot))
        {
            BaseStock full = sim.State.StockOf(b.id);
            Empty(full);
            full.Add(sim.State.TargetOf(b.id));
        }
        sim.State.StockOf("yokosuka").Add("AirToAir", 1000);
        sim.State.StockOf("yokosuka").JetFuelT += 5000;
        int kadenaAam = sim.State.TargetOf("kadena").AmmoOf("AirToAir");
        int floor = sim.State.TargetOf("ching_chuan_kang").AmmoOf("AirToAir");
        Assert.True(kadenaAam > floor && floor == Logistics.TypicalSquadron(sim.State, sim.Catalog, "blue").AmmoOf("AirToAir"), "(Ching Chuan Kang wants only an air base's floor of missiles yet)");

        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        int based = eagles.Airframes.Count;
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 4, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight flight = sim.State.Flights.First(f => f.Name == "Eagle 1");
        flight.Position = sim.State.Position(sim.State.Definition.Base("ching_chuan_kang"));
        sim.Air.UpdateFlight(flight, 0, 0, arrived: true);
        Assert.True(sim.State.Squadrons.Any(s => s.BaseId == "ching_chuan_kang" && s.Airframes.Count == 4), "the flight is based there now");

        int moved = (kadenaAam - floor) * 4 / based;
        Assert.True(sim.State.TargetOf("ching_chuan_kang").AmmoOf("AirToAir") == floor + moved, $"Ching Chuan Kang wants {moved} AAMs, got {sim.State.TargetOf("ching_chuan_kang").AmmoOf("AirToAir")}");
        Assert.True(sim.State.TargetOf("kadena").AmmoOf("AirToAir") == kadenaAam - moved, "Kadena wants that much less");
        Assert.True(sim.State.TargetOf("ching_chuan_kang").JetFuelT > 0, "and aviation fuel");
        // (Its fly-away kit spent: RebasedFlightBringsItsKit.)
        Empty(sim.State.StockOf("ching_chuan_kang"));

        // ((Rework N2) Its lane asks for them, and brings some.)
        LaneFlowRow lane = sim.Flow.RowOf(sim.State.Definition.Base("ching_chuan_kang"));
        Assert.True(lane != null && lane.Ask.TryGetValue("AirToAir", out double asked) && asked > 0,
            $"its lane asks for missiles (lane {lane?.Lane.Key}, lacks {(lane != null && lane.Lack.TryGetValue("AirToAir", out double l) ? l : -1)}, "
            + $"unreached: {string.Join(", ", sim.Lanes.Network.Unreached)}; Yokosuka {sim.State.StockOf("yokosuka").AmmoOf("AirToAir")} of {sim.State.TargetOf("yokosuka").AmmoOf("AirToAir")})");
        sim.Advance(sim.State.Now.AddHours(LaneFlow.IntervalMaxHours * 2 + 0.1));
        Assert.True(sim.State.StockOf("ching_chuan_kang").AmmoOf("AirToAir") > 0, "its lane brings missiles to Ching Chuan Kang");
    }

    // A flight staying at another field brings its fly-away kit from its old field's stocks (and its port's): two sorties of
    // each loadout for each of its aircraft, and fuel, so it can fly from there at once (a rebased squadron launched
    // nothing into a battle before), and the landing message says how many sorties; from a field with none, nothing comes;
    // from a field the enemy took meanwhile, nothing either, and its target is left alone.
    public static void RebasedFlightBringsItsKit()
    {
        foreach (string kind in new[] { "stocked", "empty", "taken", "port" })
        {
            CampaignSim sim = World();
            BaseStock kadena = sim.State.StockOf("kadena"), cck = sim.State.StockOf("ching_chuan_kang");
            Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
            sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 4, "Eagle 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(20));
            Flight flight = sim.State.Flights.First(f => f.Name == "Eagle 1");
            // (Once airborne: Kadena's stocks, and its port's, as the case wants them.)
            Empty(cck);
            Empty(kadena);
            string port = sim.State.Definition.Base("kadena").port;
            if (port != null)
                Empty(sim.State.StockOf(port));
            if (kind == "stocked" || kind == "taken")
            {
                kadena.Add("AirToAir", 500);
                kadena.JetFuelT = 2000;
            }
            if (kind == "port")
            {
                // Kadena short: its port (White Beach, which feeds it) makes up the rest.
                Assert.True(port != null, "(Kadena has a port)");
                kadena.Add("AirToAir", 10);
                sim.State.StockOf(port).Add("AirToAir", 500);
                sim.State.StockOf(port).JetFuelT = 2000;
            }
            if (kind == "taken")
                sim.State.BaseOwner["kadena"] = "red";
            int kadenaTarget = sim.State.TargetOf("kadena").AmmoOf("AirToAir");
            int cckFloor = sim.State.TargetOf("ching_chuan_kang").AmmoOf("AirToAir");
            int carried = flight.Weapons.TryGetValue("aam", out int c) ? c : 0;
            int messages = sim.State.Messages.Count;
            flight.Position = sim.State.Position(sim.State.Definition.Base("ching_chuan_kang"));
            sim.Air.UpdateFlight(flight, 0, 0, arrived: true);
            string landed = sim.State.Messages.Skip(messages).FirstOrDefault(m => m.Text.Contains("landed at"))?.Text ?? "";

            AircraftSpec f15 = sim.Catalog.Aircraft("usaf_f-15c");
            int kit = f15.Loadouts.Sum(l => l.Weapons.TryGetValue("aam", out int n) ? n : 0) * 4 * Logistics.KitSorties;
            if (kind == "stocked")
            {
                Assert.True(kit > 0 && cck.AmmoOf("AirToAir") == carried + kit, $"the kit's {kit} AAMs and the {carried} carried at Ching Chuan Kang ({cck.AmmoOf("AirToAir")})");
                Assert.True(kadena.AmmoOf("AirToAir") == 500 - kit && cck.JetFuelT > 0 && kadena.JetFuelT < 2000, "taken from Kadena, fuel too");
                Assert.True(sim.Logistics.CanArm("ching_chuan_kang", f15.Loadout("AirToAir"), 4) == 4, "all four can fly from there");
                Assert.True(landed.Contains("fly-away kit") && landed.Contains("sorties of AirToAir"), $"the landing message says so: {landed}");
            }
            else if (kind == "empty")
            {
                Assert.True(cck.AmmoOf("AirToAir") == carried && kadena.AmmoOf("AirToAir") == 0, "nothing to bring: only what it carried");
                Assert.True(landed.Contains("nothing there to arm it") && landed.Contains("had no kit"), $"the landing message says so: {landed}");
            }
            else if (kind == "port")
            {
                Assert.True(cck.AmmoOf("AirToAir") == carried + kit && kadena.AmmoOf("AirToAir") == 0 && sim.State.StockOf(port).AmmoOf("AirToAir") == 500 - (kit - 10),
                    $"Kadena's 10 and the rest from its port ({cck.AmmoOf("AirToAir")} at Ching Chuan Kang)");
                Assert.True(cck.JetFuelT > 0 && landed.Contains("fly-away kit"), $"fuel too, and said: {landed}");
            }
            else
            {
                Assert.True(cck.AmmoOf("AirToAir") == carried && kadena.AmmoOf("AirToAir") == 500, "nothing from a field in enemy hands");
                Assert.True(sim.State.TargetOf("kadena").AmmoOf("AirToAir") == kadenaTarget, "whose target is left alone");
                Assert.True(sim.State.TargetOf("ching_chuan_kang").AmmoOf("AirToAir") > cckFloor, "the new field wants their weapons all the same");
                Assert.True(landed.Contains("enemy hands"), $"the landing message says why: {landed}");
            }
        }
    }

    // Sorties from one field share its stock: two of the same squadron's, with weapons for three aircraft between them,
    // launch three into the battle, not four; a rebased squadron's sortie from its new field (its kit) flies.
    public static void SortiesShareTheirFieldsStock()
    {
        CampaignSim sim = World();
        Squadron eagles = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        foreach (Airframe a in eagles.Airframes)
            a.Status = AirframeStatus.Ready;
        AircraftSpec f15 = sim.Catalog.Aircraft("usaf_f-15c");
        LoadoutSpec a2a = f15.Loadout("AirToAir");
        BaseStock kadena = sim.State.StockOf("kadena");
        Empty(kadena);
        foreach (var supply in SupplyClasses.ByClass(sim.Catalog, a2a.Weapons))
            kadena.Add(supply.Key, supply.Value * 3);
        kadena.JetFuelT = 1000;
        var engagement = new Engagement { Id = 995, Point = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("kadena")), 270, 100), PlayerSideId = "blue", EnemySideId = "red" };
        var deployment = new Deployment();
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagles, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        int launched = sim.Battles.Plan(engagement, deployment).Units.Count(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == "blue");
        Assert.True(launched == 3, $"weapons for three: three fly ({launched})");

        // Rebased with its kit: its sortie from the new field flies.
        foreach (var supply in SupplyClasses.ByClass(sim.Catalog, a2a.Weapons))
            kadena.Add(supply.Key, 100);
        sim.Air.Launch(sim.Air.Prepare(eagles, "usaf_f-15c", "AirToAir", 2, "Eagle 2", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(20));
        Flight flight = sim.State.Flights.First(f => f.Name == "Eagle 2");
        // (It fired everything, and Ching Chuan Kang had nothing: only the kit can arm it there.)
        flight.Weapons.Clear();
        Empty(sim.State.StockOf("ching_chuan_kang"));
        flight.Position = sim.State.Position(sim.State.Definition.Base("ching_chuan_kang"));
        sim.Air.UpdateFlight(flight, 0, 0, arrived: true);
        Squadron rebased = sim.State.Squadrons.First(s => s.BaseId == "ching_chuan_kang" && s.Airframes.Count > 0);
        foreach (Airframe a in rebased.Airframes)
            a.Status = AirframeStatus.Ready;
        var there = new Deployment();
        there.Sorties.Add(new AirfieldSortie { Squadron = rebased, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        launched = sim.Battles.Plan(new Engagement { Id = 996, Point = engagement.Point, PlayerSideId = "blue", EnemySideId = "red" }, there)
            .Units.Count(u => u.Kind == BattleUnitKind.Aircraft && u.SideId == "blue");
        Assert.True(launched == 2, $"the rebased pair flies from Ching Chuan Kang ({launched})");
    }

    // The convoy manager: a convoy held stays where it is (supply doesn't send it on) until sent on again.
    public static void HeldConvoyWaits()
    {
        CampaignSim sim = World();
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        sim.Advance(sim.State.Now.AddHours(2));
        Assert.True(sim.Supply.Hold(convoy) == null && convoy.Convoy.Holding && convoy.Route.Count == 0, "held");
        GeoPoint at = convoy.Position;
        sim.Advance(sim.State.Now.AddHours(7));
        Assert.True(convoy.Route.Count == 0 && GeoPoint.DistanceNm(convoy.Position, at) < 0.1 && sim.State.TaskForces.Contains(convoy), "still there");
        Assert.True(sim.Supply.Resume(convoy) == null && !convoy.Convoy.Holding && convoy.Route.Count > 0, "sent on");
        Assert.True(GeoPoint.DistanceNm(convoy.Route.Last().Point, sim.State.Position(sim.State.Definition.Base("guam"))) < 5, "for Guam");
    }

    // A convoy rerouted to another of our bases sails there, is renamed, and unloads there; not to an enemy base.
    public static void ReroutedConvoyUnloadsElsewhere()
    {
        CampaignSim sim = World();
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        sim.Advance(sim.State.Now.AddHours(2));
        BaseDefinition sasebo = sim.State.Definition.Base("sasebo"), vladivostok = sim.State.Definition.Base("vladivostok");
        Assert.True(sim.Supply.RerouteTargets(convoy).Contains(sasebo) && !sim.Supply.RerouteTargets(convoy).Contains(vladivostok), "ours only");
        Assert.True(sim.Supply.Reroute(convoy, vladivostok) != null, "not to an enemy base");
        Assert.True(sim.Supply.Reroute(convoy, sasebo) == null && convoy.Convoy.ToBaseId == "sasebo" && convoy.Name.EndsWith("to Sasebo"), $"rerouted ({convoy.Name})");
        double fuel = sim.State.StockOf("sasebo").ShipFuelT;
        for (int i = 0; i < 20 && convoy.Convoy.Phase == ConvoyPhase.Outbound; i++)
            sim.Advance(sim.State.Now.AddHours(6));
        Assert.True(convoy.Convoy.Phase == ConvoyPhase.Returning && sim.State.StockOf("sasebo").ShipFuelT >= fuel + 8999, "unloaded at Sasebo, then home");
    }

    // Our convoy's destination captured while it is at sea: it turns home with its cargo (0.19), and can be rerouted.
    public static void ConvoyTurnsHomeWhenItsBaseFalls()
    {
        CampaignSim sim = World();
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });
        sim.Advance(sim.State.Now.AddHours(2));
        sim.Invasions.Capture(sim.State.Definition.Base("guam"), "red", new List<GroundUnit>());
        GeoPoint home = sim.State.Position(sim.State.Definition.Base("yokosuka"));
        Assert.True(sim.State.TaskForces.Contains(convoy) && convoy.Convoy.Phase == ConvoyPhase.Returning && convoy.Convoy.Cargo.ShipFuelT == 9000
                    && GeoPoint.DistanceNm(convoy.Route.Last().Point, home) < 5, "home with its cargo");
        Assert.True(sim.State.Messages.Any(m => m.Text.Contains("has fallen; turning back for Yokosuka")), "told");
        Assert.True(sim.Supply.Reroute(convoy, sim.State.Definition.Base("sasebo")) == null && convoy.Convoy.Phase == ConvoyPhase.Outbound && convoy.Convoy.ToBaseId == "sasebo", "rerouted");
    }

    // Rerouted to an island airfield (no port): it unloads once within 20 nm of it.
    public static void ConvoyReroutedToAnIslandAirfield()
    {
        CampaignSim sim = World();
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 2000 });
        GeoPoint wake = sim.State.Position(sim.State.Definition.Base("wake"));
        convoy.Position = GeoPoint.Offset(wake, 270, 80);
        Assert.True(sim.Supply.Reroute(convoy, sim.State.Definition.Base("wake")) == null, "rerouted to Wake");
        double fuel = sim.State.StockOf("wake").ShipFuelT;
        for (int i = 0; i < 4 && convoy.Convoy.Phase == ConvoyPhase.Outbound; i++)
            sim.Advance(sim.State.Now.AddHours(3));
        Assert.True(convoy.Convoy.Phase == ConvoyPhase.Returning && convoy.AtSea && sim.State.StockOf("wake").ShipFuelT >= fuel + 1999, "unloaded at Wake, home at once");
    }

    // Priority: a High base counts as short while only a little short; a Low one once it runs low (Shortfall: the airlifts the AI flies by
    // itself; (rework N2) the lanes weigh priorities by 3/2/1 instead, LaneFlowTests).
    public static void PriorityDecidesWhenABaseIsShort()
    {
        CampaignSim sim = World();
        BaseStock guam = sim.State.StockOf("guam");
        Empty(guam);
        guam.Add(sim.State.TargetOf("guam"), 0.8);
        sim.State.SupplyPriorities["guam"] = SupplyPriority.Low;
        Assert.True(sim.Supply.Shortfall(sim.State.Definition.Base("guam")).IsEmpty, "Low: 80 % is enough");
        sim.State.SupplyPriorities["guam"] = SupplyPriority.Medium;
        Assert.True(sim.Supply.Shortfall(sim.State.Definition.Base("guam")).IsEmpty, "Medium: 80 % is enough");
        sim.State.SupplyPriorities["guam"] = SupplyPriority.High;
        Assert.True(!sim.Supply.Shortfall(sim.State.Definition.Base("guam")).IsEmpty, "High: 80 % is short");
    }
}
