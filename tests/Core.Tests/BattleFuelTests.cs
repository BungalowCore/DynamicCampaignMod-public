using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.22, batch 3b part 2) Campaign aircraft's fuel in a played battle (the fuel synced, and sent home at
// bingo): Sim/BattleFuel, Battles.Apply's flights (0.23, B1b: one FlightExit per aircraft, in place of 0.22's fuelLeft and
// bingo; the game's side, BattleSession, sets and reads it); and the player's "Raid inbound" alert (BaseStrikes.WarnRaids).
internal static class BattleFuelTests
{
    // ((1.0.1 package 7: friendly F-5Es strafed ships with guns after their Bullpups were gone) The allied commanders' strike aircraft
    // in a Career battle are watched as the enemy's raids are (BattleFuel.Raids: CheckStrikes sends a flight home once its strike weapons are
    // gone, StrikeDone, guns never a strike weapon); the player's own aircraft never.
    public static void AlliedStrikersGoHomeWinchester()
    {
        CampaignSim sim = TestWorld.NewSim();
        var plan = new BattlePlan { Engagement = new Engagement { PlayerSideId = "blue", EnemySideId = "red" } };
        plan.Units.Add(new BattleUnit { Tag = "ally", SideId = "blue", Allied = true, Kind = BattleUnitKind.Aircraft, UnitIni = "usaf_f-5e", MissionType = "AntiShip", GroupId = 1 });
        plan.Units.Add(new BattleUnit { Tag = "mine", SideId = "blue", Kind = BattleUnitKind.Aircraft, UnitIni = "usaf_f-5e", MissionType = "AntiShip", GroupId = 2 });
        Dictionary<string, RaidMember> raids = BattleFuel.Raids(sim.State, plan);
        Assert.True(raids.ContainsKey("ally") && raids["ally"].Striker && !raids.ContainsKey("mine"), $"the ally's striker watched, his own not ({string.Join(", ", raids.Keys)})");
        var gun = new WeaponSpec { Key = "gun", Category = AmmoCategory.Gun, Asuw = true };
        Assert.True(!BattleFuel.StrikeWeapon(gun), "a gun is no strike weapon: a flight with only its gun left is done");
    }

    // Four P-3Cs airborne 20 minutes from Atsugi and two F-15Cs of the 18th TFW off Kadena in the battle.
    private static (CampaignSim Sim, BattlePlan Plan, Flight Flight) Battle()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "VP-40"), "usn_p-3c", "AirToAir", 4, "Eagle 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(40));
        Flight eagles = sim.State.Flights.Single(f => f.Name == "Eagle 1");
        var engagement = new Engagement { Id = 3301, Point = new GeoPoint(30.0, 135.0), PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        var deployment = new Deployment();
        deployment.Flights.Add(eagles);
        Squadron eagle = sim.State.Squadrons.First(s => s.Name == "18th TFW");
        deployment.Sorties.Add(new AirfieldSortie { Squadron = eagle, UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        return (sim, sim.Battles.Plan(engagement, deployment), eagles);
    }

    // A flight comes into the battle with its fuel as the campaign has it (its share of a full load), its reserve and its way home;
    // one off its field in the battle starts full; the game's range is set to the same share of its own.
    public static void FlightsComeIntoBattleWithTheirFuel()
    {
        var (sim, plan, eagles) = Battle();
        List<BattleUnit> flight = plan.Units.Where(u => u.Flight == eagles).ToList();
        double share = eagles.FuelNm / eagles.MaxFuelNm;
        GeoPoint atsugi = sim.State.Position(sim.State.Base(sim.State.Squadron(eagles.SquadronId).BaseId));
        Assert.True(flight.Count == 4 && share < 1 && flight.All(u => Math.Abs(u.FuelShare - share) < 1e-9 && u.FullFuelNm == eagles.MaxFuelNm
                                                                       && Math.Abs(u.ReserveNm - AirOperations.ReserveNm(eagles)) < 1e-9 && u.HomeField.HasValue && GeoPoint.DistanceNm(u.HomeField.Value, atsugi) < 1e-6),
            $"its share {share:P1}, reserve and field");
        List<BattleUnit> sortie = plan.Units.Where(u => u.Flight == null && u.Kind == BattleUnitKind.Aircraft).ToList();
        Assert.True(sortie.Count == 2 && sortie.All(u => u.FuelShare == 1 && u.HomeField.HasValue && GeoPoint.DistanceNm(u.HomeField.Value, sim.State.Position(sim.State.Base("kadena"))) < 1e-6 && u.FullFuelNm > 0), "a sortie: full, home to its field");
        Assert.True(Math.Abs(BattleFuel.StartRange(flight[0], 2000) - 2000 * share) < 1e-6, "the game's range: the same share");
    }

    // Bingo: what it has left flies no farther than its field, its reserve and a margin; none without a field to go to.
    public static void BingoIsTheWayHome()
    {
        var unit = new BattleUnit { Kind = BattleUnitKind.Aircraft, FullFuelNm = 1000, ReserveNm = 80, HomeField = new GeoPoint(30, 140) };
        GeoPoint at = GeoPoint.Offset(new GeoPoint(30, 140), 270, 300);
        Assert.True(!BattleFuel.Bingo(unit, at, 0.40) && BattleFuel.Bingo(unit, at, 0.38), "300 nm out, 80 nm of reserve: at 38 % (380 nm) it goes, at 40 % not yet");
        unit.HomeField = null;
        Assert.True(!BattleFuel.Bingo(unit, at, 0.01), "no field: never");
    }

    // After the battle: its flight carries the fuel read from the battle (the least of its aircraft's), never below its reserve;
    // aircraft gone at bingo aren't lost, and their flight goes home ("bingo fuel"). (0.23, B1b: one record per aircraft, FlightExit,
    // in place of the shares and the bingo set.)
    public static void BingoSendsThemHome()
    {
        var (sim, plan, eagles) = Battle();
        List<BattleUnit> flight = plan.Units.Where(u => u.Flight == eagles).ToList();
        var fuel = flight.ToDictionary(u => u.Tag, u => new FlightExit { FuelShare = 0.35 });
        fuel[flight[1].Tag].FuelShare = 0.20;
        fuel[flight[0].Tag].Reason = BattleFuel.BingoReason;
        fuel[flight[0].Tag].Left = FlightLeft.Clear;
        sim.Battles.Apply(plan, new HashSet<string>(), 1.5, flights: fuel);
        Assert.True(sim.State.Flights.Contains(eagles) && eagles.Airframes.Count == 4, "none lost");
        double expected = Math.Max(AirOperations.ReserveNm(eagles), 0.20 * eagles.MaxFuelNm);
        Assert.True(Math.Abs(eagles.FuelNm - expected) < 1e-6, $"the least read back ({eagles.FuelNm:0} nm)");
        Assert.True(eagles.Returning && eagles.ReturnReason.StartsWith("bingo fuel"), $"home: {eagles.ReturnReason}");
        // (A reading high, as after dropped tanks, never refuels it: at most what it came in with; 0.22.1, no
        // longer less the whole battle's burn, which it hadn't flown: the reading is what it has, HotfixTests.)
        var (sim2, plan2, eagles2) = Battle();
        double came = eagles2.FuelNm;
        sim2.Battles.Apply(plan2, new HashSet<string>(), 1.5, flights: plan2.Units.Where(u => u.Flight == eagles2).ToDictionary(u => u.Tag, u => new FlightExit { FuelShare = 1.0 }));
        Assert.True(Math.Abs(eagles2.FuelNm - came) < 1e-6, $"no free refuel ({eagles2.FuelNm:0} of {came:0} nm)");
    }

    // (0.25, battle fixes item 2: an aircraft despawns only when its origin base is not on the map; aircraft from a
    // carrier never despawn; those whose base is not in the battle fly far, some 300 nm) An aircraft at
    // bingo with its home beyond the battle flies its way home and leaves only there (or 300 nm from every unit, or all but dry),
    // never with a weapon coming at it; one with its home on the map never leaves (it lands there). Before: out once clear of the
    // fight (no enemy within 40 nm, no fighter within 110 nm), often within half a second.
    public static void BingoLeavesOnlyAtItsWayHome()
    {
        var at = new GeoPoint(30, 140);
        var near = new List<GeoPoint> { GeoPoint.Offset(at, 90, 20) };
        var clear = new List<GeoPoint> { GeoPoint.Offset(at, 90, 120) };
        Assert.True(BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, clear) == FlightLeft.Stayed,
            "clear of the fight, 120 nm from every unit, short of its way home: it stays (0.24 took it out here)");
        Assert.True(BattleFuel.Leaves(BattleFuel.BingoReason, false, false, true, at, near) == FlightLeft.Clear, "at its way home: gone, whoever is near");
        Assert.True(BattleFuel.Leaves(BattleFuel.BingoReason, false, true, true, at, clear) == FlightLeft.Stayed, "a missile at it: it stays");
        Assert.True(BattleFuel.Leaves(BattleFuel.BingoReason, true, false, true, at, clear) == FlightLeft.Stayed
                    && BattleFuel.Leaves(BattleFuel.BingoReason, true, false, false, at, new List<GeoPoint>(), runningDry: true) == FlightLeft.Stayed,
            "its home on the map (a field of the battle, its own carrier): never taken out, it lands there");
        Assert.True(BattleFuel.Leaves(null, false, false, true, at, clear) == FlightLeft.Stayed, "not going home: stays");
        // The failsafes: 300 nm from every unit of either side, or its fuel all but gone (the game would destroy it dry).
        // No unit at all isn't far: it flies on to its way home, seen leaving.
        Assert.True(BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, new List<GeoPoint> { GeoPoint.Offset(at, 0, 299) }) == FlightLeft.Stayed
                    && BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, new List<GeoPoint> { GeoPoint.Offset(at, 0, 301) }) == FlightLeft.Clear, "300 nm from every unit");
        Assert.True(BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, null) == FlightLeft.Stayed
                    && BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, new List<GeoPoint>()) == FlightLeft.Stayed && !BattleFuel.Far(at, null),
                    "none at all: not far, it flies on");
        Assert.True(BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, near, runningDry: true) == FlightLeft.Clear
                    && BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, near, runningDry: false) == FlightLeft.Stayed, "all but dry: out, not lost");
        Assert.True(BattleFuel.WayHomeNm == 300 && BattleFuel.FarNm == 300, "far is 300 nm");
        // (5 nm could be skipped between two looks at high time compression) All but dry: what it has at the
        // game's burn for its load, no more than MarginNm and twice the way it flies between two looks of half a second (real time).
        Assert.True(Math.Abs(BattleFuel.DryNm(600, 0.5, 1) - (BattleFuel.MarginNm + 2 * 600 * 0.5 / 3600)) < 1e-9
                    && Math.Abs(BattleFuel.DryNm(600, 0.5, 60) - (BattleFuel.MarginNm + 10)) < 1e-9, "5 nm and twice 1/12 nm at 1x; and twice 5 nm at 60x");
        Assert.True(BattleFuel.DryNm(-5, 0.5, 0) == BattleFuel.MarginNm && BattleFuel.DryNm(600, 0.5, 0.5) == BattleFuel.DryNm(600, 0.5, 1), "no less than the margin; no slower than 1x");
        Assert.True(BattleFuel.RunningDry(12, 1, BattleFuel.DryNm(600, 0.5, 60)) && !BattleFuel.RunningDry(12, 1, BattleFuel.DryNm(600, 0.5, 1)),
                    "12 nm left: dry at 60x, not at 1x");
        Assert.True(BattleFuel.RunningDry(20, 2, 10) && !BattleFuel.RunningDry(20, 1, 10) && BattleFuel.RunningDry(20, 0.5, 20), "at the game's burn for its load (never below 1)");
        // At its way home: within 5 nm of the waypoint it was sent to; none, never.
        GeoPoint way = GeoPoint.Offset(at, 45, 4.9);
        Assert.True(BattleFuel.ReachedWayHome(at, way) && !BattleFuel.ReachedWayHome(at, GeoPoint.Offset(at, 45, 5.1)) && !BattleFuel.ReachedWayHome(at, null),
            "within ReachedNm of its waypoint home");
        // At bingo as the battle starts (a flight already going home on the campaign's own bingo): it turns for home, no more.
        var unit = new BattleUnit { Kind = BattleUnitKind.Aircraft, FullFuelNm = 1000, ReserveNm = 80, HomeField = GeoPoint.Offset(at, 270, 200), FuelShare = 0.28 };
        Assert.True(BattleFuel.Bingo(unit, at, unit.FuelShare) && BattleFuel.Leaves(BattleFuel.BingoReason, false, false, false, at, near) == FlightLeft.Stayed,
            "at bingo with the enemy near: still in the battle");
    }
    // An enemy strike flying at one of the player's bases: "Raid inbound", an alert, once, as soon as
    // the player's side sees it (without the fog at once; under it, once a fresh contact holds it).
    public static void RaidsInboundAreTold()
    {
        foreach (bool fog in new[] { false, true })
        {
            CampaignSim sim = TestWorld.NewSim(c => c.fogOfWar = fog);
            sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
            Squadron bombers = sim.State.Squadrons.First(s => s.Name == "Backfire Regiment");
            sim.Air.Launch(sim.Air.Prepare(bombers, "wp_tu-22m2", "AntiShip", 2, "Raid 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(40));
            Flight raid = sim.State.Flights.First(f => f.Name == "Raid 1");
            raid.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = "sasebo", Point = sim.State.Position(sim.State.Base("sasebo")) };
            int Told() => sim.State.Feed.Count(m => m.Text.StartsWith("Raid inbound") && m.Level == MessageLevel.Alert);
            sim.State.IntelOf("blue").Contacts.Remove(raid.Id);
            sim.Strikes.WarnRaids();
            if (fog)
            {
                Assert.True(Told() == 0, "under the fog, unseen: nothing");
                sim.State.IntelOf("blue").Contacts[raid.Id] = new Contact { MoverId = raid.Id, Kind = ContactKind.Air, Position = raid.Position, LastSeen = sim.State.Now, Count = 2 };
                sim.Strikes.WarnRaids();
            }
            Assert.True(Told() == 1 && sim.State.Feed.Last(m => m.Text.StartsWith("Raid inbound")).Text.Contains("Sasebo"), $"fog {fog}: told, with its target");
            sim.Strikes.WarnRaids();
            Assert.True(Told() == 1, "once");
        }
    }
}
