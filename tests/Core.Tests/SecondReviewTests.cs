using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Fixes batch R1 (0.22): land units' cooldown and the capture rule, the battle's exit beside bases, AI landings short of lift, prices, base
// strikes' SAM fire, the AI's aircraft cap and port strikes, renown, the AI's underway replenishment, land units' reach, holds
// stopped by warships, convoy escorts' value, the south, and state and AI fixes.
internal static class SecondReviewTests
{
    private static TaskForce Named(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    // A group of the side at sea at `at`, of these ships.
    private static TaskForce AtSea(CampaignSim sim, string side, string name, GeoPoint at, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = side, Nation = side == "red" ? "Soviet" : "US", Position = at, SpeedKnots = 20 };
        foreach (string unit in units)
            group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {group.Ships.Count + 1}", Fuel = 1 });
        sim.State.TaskForces.Add(group);
        return group;
    }

    // --- Land units destroyed stay destroyed 48 h -----------------------------------------------------------------

    // A cooldown for destroyed land units (48 h): a battery and a ground unit destroyed in a battle by Zhoushan are
    // missing from its defence for 48 h (the next battle there fields the survivors), then back; its stock untouched; taken, its
    // losses go with the old holder.
    public static void LandUnitsDestroyedStayDestroyedTwoDays()
    {
        CampaignSim sim = BaseDefenceTests.World();
        BaseDefenceTests.Stock(sim, "zhoushan", 1);
        BaseDefinition zhoushan = sim.State.Definition.Base("zhoushan");
        TaskForce desron = Named(sim, "DESRON 15");
        BaseDefenceTests.Off(sim, desron, "zhoushan");
        var engagement = new Engagement { Id = 9101, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { desron } });
        List<BattleUnit> land = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == "zhoushan").ToList();
        Assert.True(land.Count == 9, $"(9 land units: {land.Count})");
        BattleUnit battery = land.First(u => u.UnitIni == "pla_hy-2_launcher"), tank = land.First(u => u.UnitIni == "pla_lt_type_63");
        sim.Battles.Apply(plan, new HashSet<string> { battery.Tag, tank.Tag }, 1);
        Assert.True(sim.Invasions.DefendersOf(zhoushan).Count == 7 && sim.Invasions.BatteriesOf(zhoushan).Count == 3 && sim.Invasions.Batteries(zhoushan) == 4,
                    $"7 left, 3 batteries (by its stock still 4): {string.Join(", ", sim.Invasions.DefendersOf(zhoushan))}");
        Assert.True(sim.Invasions.DescribeDefence(zhoushan).StartsWith("3 anti-ship batteries"), sim.Invasions.DescribeDefence(zhoushan));
        var again = new Engagement { Id = 9102, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        Assert.True(sim.Battles.Plan(again, new Deployment { TaskForces = { desron } }).Units.Count(u => u.Kind == BattleUnitKind.Land && u.BaseId == "zhoushan") == 7,
                    "the next battle there fields the survivors");
        sim.State.Now = sim.State.Now.AddHours(Invasions.LandLossHours - 1);
        sim.Invasions.Update();
        Assert.True(sim.Invasions.DefendersOf(zhoushan).Count == 7, "still missing a day and more on");
        sim.State.Now = sim.State.Now.AddHours(1.01);
        sim.Invasions.Update();
        // (The troops back after 48 h; the battery, stored, gone for good.)
        Assert.True(sim.Invasions.DefendersOf(zhoushan).Count == 8 && sim.Invasions.BatteriesOf(zhoushan).Count == 3 && sim.State.LandUnitsLost.Count == 0, "the tank back after 48 h, the battery gone");
        Assert.True(Invasions.LandLossHours == 48, "48 h");

        sim.State.LandUnitsLost.Add(new LandUnitLoss { BaseId = "zhoushan", UnitIni = "pla_hy-2_launcher", Until = sim.State.Now.AddHours(10) });
        sim.Invasions.Capture(zhoushan, "blue", new List<GroundUnit>());
        Assert.True(sim.State.LandUnitsLost.Count == 0, "taken: the losses were the old holder's");
    }

    // --- The capture rule: all land units destroyed first, a battle at the beach (a new battle at 20 nm) -------------------

    // Our landing within 20 nm of Fuzhou with its land units standing: no hold, a contact at the beach (after its approach's), at
    // most every 2 h. ((Rework G3b: "remove it") On this classic test world too it is the battle ashore's (Invasions.Ashore.cs), and
    // no hold ever begins, its defences destroyed or not: the battle ashore decides. The AI's hold on our bases: HistoricalStartTests.)
    public static void TheHoldWaitsForTheDefencesAshore()
    {
        CampaignSim sim = BaseDefenceTests.World();
        BaseDefenceTests.Stock(sim, "fuzhou", 1);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce arg = Named(sim, "ARG Tarawa");
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        BaseDefenceTests.Off(sim, arg, "fuzhou");
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null && sim.Invasions.LandUnitsLeft(fuzhou) > 0, "(invading Fuzhou, its defences standing)");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingEngagement?.Landing is Landing { Approach: true, Beach: false }, "first the approach's contact");
        TestWorld.Pass(sim);
        // (The two battles kept separate, with a 4 h timer in between as in the old system.) The battle ashore
        // 4 h after the approach's contact, not at the next step: the clock run on in 10-minute steps, any other contact passed over.
        DateTime ashoreAt = sim.State.AshoreWaits.Values.Single().At;
        Assert.True(Math.Abs((ashoreAt - sim.State.Now).TotalHours - Invasions.InvadeHours) < 0.1, $"(the wait: {(ashoreAt - sim.State.Now).TotalHours:0.00} h)");
        Engagement beach = null;
        for (int step = 0; step < 30 && beach == null; step++)
        {
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (sim.State.PendingEngagement?.Landing?.Ashore == true)
                beach = sim.State.PendingEngagement;
            else
                TestWorld.Pass(sim);
        }
        Assert.True(beach?.Landing is Landing { Beach: true, Ashore: true } && beach.Landing.BaseId == "fuzhou" && arg.Mission?.HoldSince == null,
                    "then, within 20 nm with its land units standing, the battle ashore's contact; no hold");
        Assert.True(beach.At >= ashoreAt && beach.At <= ashoreAt.AddMinutes(15), $"4 h after the approach's ({(beach.At - ashoreAt).TotalMinutes:0} min after the wait's end)");
        Assert.True(sim.Missions.Describe(arg).Contains("battle ashore") || sim.Invasions.StateOf(arg, fuzhou, null) == Invasions.HoldState.Ashore, sim.Missions.Describe(arg));
        for (int step = 0; step < 6 * 1.5; step++)
        {
            Assert.True(step == 0 || sim.State.PendingEngagement?.Landing?.Beach != true, "no other contact at the beach within 2 h");
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        for (int step = 0; step < 6 && sim.State.PendingEngagement?.Landing?.Beach != true; step++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.PendingEngagement?.Landing?.Beach == true && arg.Mission?.HoldSince == null, "2 h on, another; still no hold");
        TestWorld.Pass(sim);
        TestWorld.DestroyDefences(sim, "fuzhou");
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.Invasions.LandUnitsLeft(fuzhou) == 0 && arg.Mission?.HoldSince == null, "its defences destroyed: still no hold, the battle ashore decides");
    }

    // --- Land units and the battle's end ------------------------------------------------------------------------------

    // With the enemy's ships gone, its tanks don't keep the battle going, nor its batteries out of their reach (a gun battery 14
    // nm, a missile one 50 nm, a SAM site by its class); in their reach they do, and leaving then auto-resolves the rest. At the
    // beach, every land unit counts (they are what it is for).
    public static void LandUnitsCountOnlyInTheirReach()
    {
        var engagement = new Engagement { Id = 9201, Point = new GeoPoint(26, 120), PlayerSideId = "blue", EnemySideId = "red" };
        GeoPoint ours = new GeoPoint(26, 120.4);
        BattlePlan Plan(string land, double nm, BattleUnitKind kind = BattleUnitKind.Ship)
        {
            var plan = new BattlePlan { Engagement = engagement };
            plan.Units.Add(new BattleUnit { Tag = "ours", SideId = "blue", UnitIni = kind == BattleUnitKind.Ship ? "usn_ff_knox_84" : "usn_f-14a", Kind = kind, Position = ours, GroupName = "us" });
            plan.Units.Add(new BattleUnit { Tag = "land", SideId = "red", UnitIni = land, Kind = BattleUnitKind.Land, Position = GeoPoint.Offset(ours, 270, nm), GroupName = "Fuzhou defences" });
            return plan;
        }
        Dictionary<string, GeoPoint> Alive(BattlePlan plan) => plan.Units.ToDictionary(u => u.Tag, u => u.Position);
        bool Gone(BattlePlan plan) => BattleExit.EnemyGone(plan, Alive(plan), new HashSet<string>());
        Assert.True(Gone(Plan("pla_lt_type_63", 5)), "a tank 5 nm off: no enemy left");
        Assert.True(!Gone(Plan("usa_spa_m110a1", 10)) && Gone(Plan("usa_spa_m110a1", 20)), "a gun battery only within 14 nm");
        Assert.True(!Gone(Plan("pla_hy-2_launcher", 45)) && Gone(Plan("pla_hy-2_launcher", 60)), "a missile battery within 50 nm");
        Assert.True(Gone(Plan("wp_sam_site_sa-2", 5)), "a SAM site has no aim at a ship");
        Assert.True(!Gone(Plan("wp_sam_site_sa-2", 20, BattleUnitKind.Aircraft)) && Gone(Plan("wp_sam_site_sa-2", 30, BattleUnitKind.Aircraft)), "an SA-2 within 25 nm of our aircraft");
        Assert.True(BattleExit.Closest(Plan("pla_lt_type_63", 5), Alive(Plan("pla_lt_type_63", 5))) == null, "a tank is no closest enemy");
        BattlePlan battery = Plan("pla_hy-2_launcher", 45);
        Assert.True(BattleExit.LandAtUs(battery, Alive(battery)), "a battery in its reach is at us at 45 nm");
        // (0.23: one round with it, 45 nm off; defences ashore are always known, so the distance is told.)
        BattleExit.Result left = BattleExit.Settle(battery, new BattleExit.Readback { Hours = 2, Alive = Alive(battery) }, new FixedCatalog());
        Assert.True(left.Settled == "withdrew under fire: 1 of ours fought one round at 45 nm", $"left within its reach: fought on ({left.Settled})");
        BattlePlan tank = Plan("pla_lt_type_63", 5);
        Assert.True(BattleExit.Settle(tank, new BattleExit.Readback { Hours = 0.1, Alive = Alive(tank) }, new FixedCatalog()).Settled == null,
                    "with only a tank left, even early: nothing settled");
        engagement.Landing = new Landing { BaseId = "fuzhou", Approach = true, Beach = true };
        BattlePlan objective = Plan("pla_lt_type_63", 5);
        objective.Units.Last().Objective = true;
        Assert.True(!Gone(objective), "at the beach the target's own tank counts");
        // (R1: those of the other places within 50 nm counted there too.)
        Assert.True(Gone(Plan("pla_lt_type_63", 5)), "another base's tank in the beach battle doesn't");
    }

    // (R1) A beach battle marks its target's land units, those of its capture place, as its objective
    // (Battles.AddDefences), not those of other places within 50 nm.
    public static void TheBeachBattlesObjectiveIsItsTargetsLandUnits()
    {
        CampaignSim sim = BaseDefenceTests.World();
        TaskForce arg = Named(sim, "ARG Tarawa");
        BaseDefenceTests.Off(sim, arg, "fuzhou");
        var engagement = new Engagement { Id = 9701, Point = arg.Position, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now,
                                          Landing = new Landing { BaseId = "fuzhou", TaskForceId = arg.Id, AttackerSideId = "blue", Approach = true, Beach = true } };
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { arg } });
        var ids = new HashSet<string>(sim.Invasions.CapturePlace(sim.State.Definition.Base("fuzhou")).Select(b => b.id));
        List<BattleUnit> land = plan.Units.Where(u => u.Kind == BattleUnitKind.Land).ToList();
        Assert.True(land.Any(u => u.Objective) && land.All(u => u.Objective == ids.Contains(u.BaseId)), $"objective: the target's own ({string.Join(", ", land.Select(u => $"{u.BaseId}:{u.Objective}"))})");
    }

    // --- Land units' reach and weapons --------------------------------------------------------------------------

    // Gun batteries fire shells within 14 nm (never a 50 nm missile); coastal missile batteries fire their missiles in the bands
    // they reach; SAM sites by class.
    public static void BatteriesFireWhatTheyAre()
    {
        var catalog = new FixedCatalog();
        var engagement = new Engagement { Id = 9301, Point = new GeoPoint(26, 120), PlayerSideId = "blue", EnemySideId = "red" };
        var plan = new BattlePlan { Engagement = engagement };
        plan.Units.Add(new BattleUnit { Tag = "gun", SideId = "blue", UnitIni = "usa_spa_m110a1", Kind = BattleUnitKind.Land, GroupName = "a" });
        plan.Units.Add(new BattleUnit { Tag = "ssm", SideId = "blue", UnitIni = "pla_hy-2_launcher", Kind = BattleUnitKind.Land, GroupName = "a" });
        for (int i = 0; i < 4; i++)
        {
            var hull = new Hull { Id = 100 + i, UnitIni = "wp_bpk_kara", Name = $"Kara {i}" };
            Logistics.Fill(hull, catalog.Ship(hull.UnitIni));
            plan.Units.Add(new BattleUnit { Tag = $"kara{i}", SideId = "red", UnitIni = hull.UnitIni, Kind = BattleUnitKind.Ship, Hull = hull, GroupName = "b", GroupId = 5 });
        }
        // ((0.26, auto-resolve step 7) The Karas a landing at its beach (they fight on): with nothing that hurts units ashore they would
        // break off after the first band, out of the howitzers' reach.)
        plan.Engagement.Landing = new Landing { Beach = true, TaskForceId = 5, AttackerSideId = "red" };
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, catalog, 7);
        Dictionary<string, int> Fired(string tag) => outcome.Fired.TryGetValue(tag, out Dictionary<string, int> f) ? f : new Dictionary<string, int>();
        Assert.True(outcome.Destroyed.Contains("gun") || Fired("gun").Keys.All(k => k == "ground-gun") && Fired("gun").ContainsKey("ground-gun"),
                    $"the howitzers fire shells ({string.Join(", ", Fired("gun").Keys)})");
        // ((0.26, auto-resolve step 3, report 3) Those its file carries (the test catalogue's for any unit: "ssm"), not "ground-ssm" made from
        // its rating.)
        Assert.True(outcome.Destroyed.Contains("ssm") || Fired("ssm").ContainsKey("ssm") && !Fired("ssm").ContainsKey("ground-ssm"),
                    $"the coastal missiles fire missiles ({string.Join(", ", Fired("ssm").Keys)})");
        Assert.True(Invasions.LandReachNm("usa_spa_m110a1") == (0, Invasions.GunRangeNm) && Invasions.LandReachNm("pla_hy-2_launcher") == (0, Invasions.MissileRangeNm)
                    && Invasions.GunRangeNm >= 12 && Invasions.GunRangeNm <= 15, "their reach");
        Assert.True(Invasions.SamRangeNm("usa_sam_site_nike_hercules") == 70 && Invasions.SamRangeNm("wp_sam_site_sa-3") == 15 && Invasions.SamRangeNm("raf_rapier_launcher") == 4
                    && Invasions.SamRangeNm("jsdf_sam_type81") == 5, "SAM sites by class");
    }

    // --- AI landings short of lift turn home; Midway: HistoricalStartTests ---------------------------------------

    // The landing aborts if the AI loses its landing ships below what the invasion needs, for all AI
    // invasions: an AI landing below its six battalions turns home, an opening one too; two openings on the
    // same base count theirs together.
    public static void AiLandingsShortOfLiftTurnHome()
    {
        foreach (bool opening in new[] { false, true })
        {
            CampaignSim sim = BaseDefenceTests.World();
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            TaskForce landing = AtSea(sim, "red", "Landing A", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
            var task = new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "sasebo", Opening = opening };
            BaseDefenceTests.Red(sim).Tasks.Add(task);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(!task.Homeward, $"six battalions: on its way ({(opening ? "opening" : "any")})");
            landing.Ships.RemoveAt(0);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(task.Homeward || !BaseDefenceTests.Red(sim).Tasks.Contains(task), $"four: home ({(opening ? "opening" : "any")})");
        }
        CampaignSim both = BaseDefenceTests.World();
        both.AI.Memory("red").NextPlan = both.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce soviet = AtSea(both, "red", "Landing S", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha", "wp_bdk_ropucha");
        TaskForce chinese = AtSea(both, "red", "Landing C", new GeoPoint(31.2, 127.2), "wp_bdk_ropucha");
        var first = new InvasionTask { Id = both.State.NextId(), MoverId = soviet.Id, BaseId = "sasebo", Opening = true };
        var second = new InvasionTask { Id = both.State.NextId(), MoverId = chinese.Id, BaseId = "sasebo", Opening = true };
        BaseDefenceTests.Red(both).Tasks.Add(first);
        BaseDefenceTests.Red(both).Tasks.Add(second);
        both.Advance(both.State.Now.AddMinutes(1));
        Assert.True(!first.Homeward && !second.Homeward && both.Invasions.LandingBattalions(soviet, both.State.Definition.Base("sasebo")) == 6,
                    "4 and 2 on the same base: six together, on their way");
        chinese.Ships.Clear();
        both.State.TaskForces.Remove(chinese);
        both.Advance(both.State.Now.AddMinutes(1));
        Assert.True(first.Homeward || !BaseDefenceTests.Red(both).Tasks.Contains(first), "the other sunk: four, home");
    }

    // --- Wing prices, the AI's aircraft cap --------------------------------------------------------------------

    // The replacement of aircraft costs 15 % of their unit cost (both sides); aircraft on carriers count for the AI's cap.
    public static void WingAircraftCostAFractionAndCountForTheCap()
    {
        CampaignSim sim = CarrierWingTests.Sim();
        CatalogueEntry entry = sim.State.Definition.catalogue.FirstOrDefault(e => e.side == "blue" && e.aircraft && e.unit == "usn_f-14a");
        double value = entry != null && entry.cost > 0 ? entry.cost : Scoring.AircraftValue(sim.Catalog.Aircraft("usn_f-14a"));
        int price = sim.Wings.PriceOf("blue", "usn_f-14a");
        Assert.True(CarrierWings.ReplaceShare == 0.15 && price == Math.Max(1, (int)Math.Round(0.15 * value)) && price < value / 5,
                    $"15 % of its price ({price} of {value})");
        Assert.True(CarrierWings.PriceOf(sim.State, sim.Catalog, "red", "wp_mig-23mld") == Math.Max(1, (int)Math.Round(0.15 * Scoring.AircraftValue(sim.Catalog.Aircraft("wp_mig-23mld"))))
                    || sim.State.Definition.catalogue.Any(e => e.side == "red" && e.unit == "wp_mig-23mld" && e.cost > 0), "the AI's too");
        // ((Rework P2) The AI's cap on the player's aircraft, Shipyards.AircraftOf, went with its orders: its half of this test with it.)
    }

    // --- Strikes on ports: the window's ship hits, merchants at half -----------------------------------------------

    // Merchants of a convoy hit in port by a strike count Scoring.MerchantShare, as at sea; its escort as merchants (an AI convoy's).
    public static void MerchantsHitInPortCountAsAtSea()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
            var convoy = new TaskForce { Id = sim.State.NextId(), Name = "Convoy 77", SideId = "red", Nation = "China", PortId = "fuzhou", Position = sim.State.Position(fuzhou) };
            for (int i = 0; i < 40; i++)
                convoy.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "civ_ms_murom", Name = $"M{i}", Fuel = 1, Damage = 0.8 });
            convoy.Convoy = new Convoy { FromBaseId = "shanghai", ToBaseId = "fuzhou", Ships = 40, Phase = ConvoyPhase.InPort };
            sim.State.TaskForces.Add(convoy);
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            var flight = new Flight
            {
                Id = sim.State.NextId(), Name = "Buff 9", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = "usaf_b-52g", LoadoutName = "StrikeHeavy",
                Position = sim.State.Position(fuzhou), SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200,
            };
            foreach (Airframe a in wing.Airframes.Take(6))
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.Weapons["bomb"] = 12 * flight.Airframes.Count;
            sim.State.Flights.Add(flight);
            sim.Strikes.Strike(flight, fuzhou);
            BattleReport report = sim.State.Reports.Last();
            int sunk = 40 - convoy.Ships.Count;
            Assert.True(sunk > 0 && Math.Abs(report.Enemy.ValueLost - sunk * Scoring.MerchantValue * Scoring.MerchantShare) < 1e-6,
                        $"{sunk} merchants sunk in port at half value ({report.Enemy.ValueLost})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // --- The AI strikes ports holding our groups -------------------------------------------------------------------

    // "apply fixes": with no field of ours holding aircraft it knows of, its Tu-16s with a strike loadout strike a port of ours
    // where our groups lie.
    public static void TheEnemyStrikesOurPorts()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            sim.State.Squadrons.RemoveAll(s => s.SideId == "blue");
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            badgers.BaseId = "longtian";
            sim.State.StockOf("longtian").Add("Bomb", 500);
            sim.State.StockOf("longtian").JetFuelT += 1000;
            TaskForce desron = Named(sim, "DESRON 15");
            desron.PortId = "keelung";
            desron.Position = sim.State.Position(sim.State.Definition.Base("keelung"));
            SideAiState red = sim.AI.Memory("red");
            DailyStrikeTests.AnyTimeToday(sim);
            red.NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            AirMissionTask strike = red.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.StrikeBase);
            Assert.True(strike != null && sim.State.Definition.Base(strike.BaseId).kind != BaseKind.AirBase
                        && sim.State.TaskForces.Any(t => t.SideId == "blue" && !t.AtSea && sim.Invasions.Place(sim.State.Definition.Base(strike.BaseId)).Any(x => x.id == t.PortId)),
                        $"a strike on a port holding our groups ({strike?.BaseId}; {string.Join(" | ", red.Tasks.Select(t => t.Describe(sim.State)))})");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // --- The AI's underway replenishment, convoy escorts -----------------------------------------------------

    // +50 % endurance on invasion and escort tasks for the AI: its landing group burns two thirds; the player's as ever.
    public static void AiInvasionsBurnTwoThirds()
    {
        CampaignSim sim = TestWorld.NewSim();
        TaskForce landing = AtSea(sim, "red", "Landing", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha");
        TaskForce plain = AtSea(sim, "red", "Plain", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha");
        sim.AI.Memory("red").Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "sasebo" });
        sim.Logistics.Burn(landing, 300);
        sim.Logistics.Burn(plain, 300);
        double used = 1 - landing.Ships[0].Fuel, usual = 1 - plain.Ships[0].Fuel;
        Assert.True(usual > 0 && Math.Abs(used - usual * Logistics.UnderwayShare) < 1e-9 && Math.Abs(Logistics.UnderwayShare - 2.0 / 3) < 1e-9, $"{used:P2} against {usual:P2}");
    }

    // The escort frigate counts at half value, as merchants do: an AI convoy's escort sunk counts MerchantShare (and the
    // 24 h halving); the player's convoy's escort its full value.
    public static void AnAiConvoysEscortCountsAsItsMerchants()
    {
        CampaignSim sim = TestWorld.NewSim();
        double Sink(string side, int id)
        {
            TaskForce convoy = AtSea(sim, side, $"Convoy {id}", new GeoPoint(20, 150), "civ_ms_murom", side == "red" ? "wp_skr_krivak1" : "usn_ff_knox_84");
            convoy.Convoy = new Convoy { FromBaseId = side == "red" ? "shanghai" : "yokosuka", ToBaseId = side == "red" ? "yulin" : "sasebo", Ships = 1, EscortId = convoy.Ships[1].Id };
            var plan = new BattlePlan { Engagement = new Engagement { Id = id, Point = convoy.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" } };
            plan.Units.Add(new BattleUnit { Tag = $"e{id}", SideId = side, UnitIni = convoy.Ships[1].UnitIni, Kind = BattleUnitKind.Ship, TaskForce = convoy, Hull = convoy.Ships[1], GroupName = convoy.Name });
            sim.Battles.Apply(plan, new HashSet<string> { $"e{id}" }, 1);
            return sim.State.Reports.Last().Sides[side].ValueLost;
        }
        double full = Scoring.ShipValue(sim.Catalog.Ship("wp_skr_krivak1"));
        Assert.True(Sink("red", 9401) == full * Scoring.MerchantShare, "red's escort: half");
        Assert.True(Sink("red", 9402) == full * Scoring.MerchantShare / 2, "another within the day: a quarter");
        Assert.True(Sink("blue", 9403) == Scoring.ShipValue(sim.Catalog.Ship("usn_ff_knox_84")), "ours: full value");
    }

    // --- Holds stop while defending warships are near; defenders stay out ---------------------------------------

    // Both ways: our hold off Fuzhou (its defences down) stops while a red warship group is within 20 nm of our landing (both
    // sides told), and runs again once it is gone; the groups that sortied for a base's defence stay off their port while the
    // landing is about, and go back in once it is gone.
    public static void HoldsStopWhileWarshipsAreNear()
    {
        CampaignSim sim = BaseDefenceTests.World();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce arg = Named(sim, "ARG Tarawa");
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        TestWorld.DestroyDefences(sim, "fuzhou");
        BaseDefenceTests.Off(sim, arg, "fuzhou");
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null, "(invading)");
        // ((Rework G3b) Our landing fights ashore now, every save: the hold here is an older save's, under way.)
        arg.Mission.HoldSince = sim.State.Now;
        for (int step = 0; step < 3; step++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(arg.Mission?.HoldSince != null, "(holding)");
        double toGo = Invasions.HoursToGo(arg.Mission.HoldSince.Value, sim.State.Now);
        TaskForce flotilla = Named(sim, "East Sea Fleet Destroyer Flotilla");
        BaseDefenceTests.Red(sim).Tasks.RemoveAll(t => t.MoverId == flotilla.Id);
        flotilla.PortId = null;
        flotilla.Position = arg.Position;
        flotilla.Route.Clear();
        for (int step = 0; step < 6; step++)
        {
            TestWorld.Pass(sim);
            flotilla.Position = arg.Position;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        double stopped = Invasions.HoursToGo(arg.Mission.HoldSince.Value, sim.State.Now);
        Assert.True(Math.Abs(stopped - toGo) <= 0.2 && sim.Invasions.StateOf(arg, fuzhou, arg.Mission.HoldSince) == Invasions.HoldState.Paused,
                    $"an hour with their warships beside it: the clock stood ({toGo:0.00} h to go, then {stopped:0.00})");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains("is stopped")) && sim.Missions.Describe(arg).Contains("stopped"), sim.Missions.Describe(arg));
        sim.State.TaskForces.Remove(flotilla);
        for (int step = 0; step < 6 * 5 && sim.State.OwnerOf("fuzhou") == "red"; step++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.OwnerOf("fuzhou") == "blue", "gone: it runs again, and takes the base");

        // The defenders: kept off the port while the landing is within 60 nm, back in once it is beyond.
        CampaignSim defence = BaseDefenceTests.World();
        defence.AI.Memory("red").NextPlan = defence.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce landing = AtSea(defence, "red", "Landing", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        BaseDefenceTests.Out(defence, landing, "sasebo", 40);
        BaseDefenceTests.Red(defence).Tasks.Add(new InvasionTask { Id = defence.State.NextId(), MoverId = landing.Id, BaseId = "sasebo", NotBefore = DateTime.MaxValue });
        defence.State.AssaultsMet.Add($"{landing.Id}>sasebo");
        TaskForce flotilla2 = defence.State.TaskForces.First(t => t.SideId == "blue" && t.PortId == "sasebo");
        defence.Orders.Sortie(flotilla2);
        flotilla2.Route.Clear();
        defence.State.Defending[flotilla2.Id] = new BaseDefence { BaseId = "sasebo", LandingId = landing.Id };
        defence.Advance(defence.State.Now.AddMinutes(1));
        Assert.True(defence.Invasions.Defends(flotilla2.Id) && flotilla2.AtSea && flotilla2.Route.Count == 0, "kept off the port while the landing is about");
        BaseDefenceTests.Out(defence, landing, "sasebo", 80);
        TestWorld.Pass(defence);
        defence.Advance(defence.State.Now.AddMinutes(1));
        Assert.True(!defence.Invasions.Defends(flotilla2.Id) && (flotilla2.DestinationPortId == "sasebo" || !flotilla2.AtSea), "the landing beyond 60 nm: back in");
    }

    // --- The south, consolidation ---------------------------------------------------------------------------------

    // "apply fixes": bases taken in the war's first days start at 55 % stocks (two batteries); the battalions that take a base for
    // the player stay ashore consolidating three days.
    public static void CapturedBasesAndConsolidation()
    {
        Assert.True(Supply.CapturedStartShare == 0.55 && (int)Math.Floor(Supply.CapturedStartShare / Invasions.BatteryShare + 1e-9) == 2, "55 %: two batteries");
        CampaignSim sim = AssaultWorld();
        TaskForce arg = Named(sim, "ARG Tarawa");
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou"), xiamen = sim.State.Definition.Base("xiamen");
        BaseDefenceTests.Off(sim, arg, "fuzhou");
        sim.Invasions.Capture(fuzhou, "blue", new List<GroundUnit>());
        Assert.True(sim.Invasions.Battalions(arg) == 0 && sim.State.Consolidating.Count == arg.Ships.Count(s => sim.Invasions.LiftOf(s) > 0), "its battalions ashore");
        string refused = sim.Missions.Invade(arg, xiamen);
        Assert.True(refused != null && refused.Contains("consolidating Fuzhou"), refused);
        sim.State.Now = sim.State.Now.AddDays(Invasions.ConsolidateDays).AddMinutes(1);
        sim.Invasions.Update();
        Assert.True(sim.Invasions.Battalions(arg) == 6 && sim.Missions.Invade(arg, xiamen) == null, "three days on, it can invade again");
    }

    // The test world with ARG Tarawa's lift (6), red's groups at sea gone and its planning frozen.
    private static CampaignSim AssaultWorld(Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
            edit?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        return sim;
    }

    // "apply fixes": a southern depot's guard stays when its landing sails (a northern one goes with it, as before).
    public static void TheSouthKeepsItsDepotGuard()
    {
        foreach (string depotId in new[] { "zhanjiang", "qingdao" })
        {
            bool north = depotId == "qingdao";
            CampaignSim sim = BaseDefenceTests.World();
            sim.State.Definition.Base(depotId).depot = true;
            // ((Rework P6, A2) The commander's own landings run only for a side the game master doesn't run for.)
            sim.State.Definition.ai.gameMaster = false;
            BaseDefinition depot = sim.State.Definition.Base(depotId);
            sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == depotId);
            TaskForce landing = Named(sim, "Amphibious Group");
            TaskForce guard = AtSea(sim, "red", "Guard Group", sim.State.Position(depot), "plan_dd_luda1", "plan_dd_luda1", "plan_dd_luda1", "plan_dd_luda1");
            foreach (TaskForce group in new[] { landing, guard })
            {
                group.PortId = depotId;
                group.Position = sim.State.Position(depot);
                group.Route.Clear();
                foreach (Hull ship in group.Ships)
                    ship.HomeId = depotId;
            }
            // (0.25, audit F25: only an escort ready to sail goes with a landing; the guard armed.)
            foreach (Hull ship in guard.Ships)
                Logistics.Fill(ship, sim.Catalog.Ship(ship.UnitIni));
            while (guard.Ships.Count < 4)
                guard.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = guard.Ships[0].UnitIni, Name = $"Extra {guard.Ships.Count}", Fuel = 1, HomeId = depotId });
            SideAiState red = BaseDefenceTests.Red(sim);
            red.Tasks.Clear();
            red.Reorganised = sim.State.Now;
            red.InvadeNow = true;
            red.NextPlan = sim.State.Now;
            int ships = guard.Ships.Count;
            sim.Advance(sim.State.Now.AddMinutes(1));
            bool taken = !sim.State.TaskForces.Contains(guard) || guard.Ships.Count < ships;
            Assert.True(north ? taken : !taken && !guard.AtSea, $"{depot.name}: its guard {(north ? "goes with the landing" : "stays")} (taken {taken})");
        }
    }

    // --- State and AI fixes ---------------------------------------------------------------------------------------

    // Break off: our landing and the boats its approach sortied part quietly, as an avoided contact (no second contact at once).
    public static void BreakingOffPartsTheForces()
    {
        CampaignSim sim = BaseDefenceTests.World();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce arg = Named(sim, "ARG Tarawa"), boats = Named(sim, "Fujian Missile Boat Squadron");
        BaseDefenceTests.Out(sim, arg, "fuzhou", 40);
        Assert.True(sim.Missions.Invade(arg, sim.State.Definition.Base("fuzhou")) == null, "(invading)");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement engagement = sim.State.PendingEngagement;
        Assert.True(engagement?.Landing?.Approach == true && engagement.Landing.Sortied.Contains(boats.Id), "(the approach, the boats sortied)");
        sim.Invasions.CallOff(engagement);
        Assert.True(sim.State.Disengaged.Any(d => d.Quiet && d.A == arg.Id && d.B == boats.Id), "quietly apart from the boats it sortied");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingEngagement == null || !sim.State.PendingEngagement.Contacts.Contains(boats), "no second contact with them at once");
    }

    // A step that fails puts the clock back where it was (the world isn't run on half brought up to date).
    public static void AFailedStepDoesNotMoveTheClock()
    {
        CampaignSim sim = TestWorld.NewSim();
        DateTime before = sim.State.Now;
        sim.State.TaskForces.Add(null);
        bool threw = false;
        try
        {
            sim.Advance(before.AddMinutes(10));
        }
        catch (Exception)
        {
            threw = true;
        }
        Assert.True(threw && sim.State.Now == before, $"failed, the clock where it was ({sim.State.Now})");
        sim.State.TaskForces.Remove(null);
        sim.Advance(before.AddMinutes(10));
        Assert.True(sim.State.Now == before.AddMinutes(10), "working again, it moves on");
    }

    // A carrier of ours sunk in port by a strike: the alert a battle gives.
    public static void ACarrierSunkInPortIsAlerted()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = CarrierWingTests.Sim();
            BaseDefinition yokosuka = sim.State.Definition.Base("yokosuka");
            sim.State.Definition.ground.airDefence.Clear();
            sim.State.Defenders.Clear();
            TaskForce group = Named(sim, "CVBG Kitty Hawk");
            group.PortId = "yokosuka";
            group.Ships.RemoveAll(s => s.UnitIni != "usn_cv_kitty_hawk");
            Hull hawk = group.Ships[0];
            hawk.Damage = 0.8;
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            for (int day = 0; day < 60 && group.Ships.Contains(hawk) && sim.State.TaskForces.Contains(group); day++)
            {
                sim.State.Now = sim.State.Now.AddHours(25);
                foreach (Airframe a in badgers.Airframes)
                    a.Status = AirframeStatus.Ready;
                var flight = new Flight
                {
                    Id = sim.State.NextId(), Name = $"Raid {day}", SideId = "red", Nation = "Soviet", SquadronId = badgers.Id, UnitIni = "wp_tu-16k", LoadoutName = "StrikeHeavy",
                    Position = sim.State.Position(yokosuka), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
                };
                foreach (Airframe a in badgers.Airframes.Take(6))
                {
                    a.Status = AirframeStatus.Airborne;
                    flight.Airframes.Add(a);
                }
                flight.Weapons["bomb"] = 12 * flight.Airframes.Count;
                sim.State.Flights.Add(flight);
                sim.Strikes.Strike(flight, yokosuka);
                sim.State.Flights.Remove(flight);
            }
            Assert.True(!group.Ships.Contains(hawk) || !sim.State.TaskForces.Contains(group), "(sunk in port in the end)");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Level == MessageLevel.Alert && m.Text.Contains("her air wing is gone with her")), "the carrier-lost alert");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // An older save with an airfield new to the campaign whose port the enemy holds now: the airfield is his too.
    public static void ANewAirfieldTakesItsPortsHolder()
    {
        CampaignSim sim = TestWorld.NewSim(c => c.bases.First(b => b.id == "longtian").port = "fuzhou");
        sim.State.BaseOwner["fuzhou"] = "blue";
        sim.State.BaseOwner.Remove("longtian");
        List<BaseDefinition> added = StateFactory.AddMissingBases(sim.State, sim.Catalog);
        Assert.True(added.Any(b => b.id == "longtian") && sim.State.OwnerOf("longtian") == "blue", $"its port's holder ({sim.State.OwnerOf("longtian")})");
    }

    // An AI carrier short of its wing goes to a depot only while one can refill it. ((Rework P2) Not by its side's points any more: a
    // supplied depot of its side, CarrierWings.RefillsAt; with every depot starved it is not sent.)
    public static void AShortWingWaitsForThePoints()
    {
        CampaignSim sim = CarrierWingTests.Sim(c => c.bases.First(b => b.id == "yokosuka").depot = true);
        // ((Decks and fields) Never the player's carriers: played as red, Kitty Hawk is the AI's.)
        sim.State.PlayerSideId = "red";
        TaskForce group = Named(sim, "CVBG Kitty Hawk");
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        Hull hawk = CarrierWingTests.KittyHawk(sim);
        ShipSpec spec = sim.Catalog.Ship(hawk.UnitIni);
        for (int i = 0; i < 15; i++)
            CarrierWings.Lose(spec, hawk, "usn_f-14a");
        Assert.True(AiTask.WingShort(sim.Catalog, group), "(a third of its wing lost)");
        sim.State.Points["blue"] = 0;
        // ((P2/P3) Only where the game master refills it: blue, the enemy here, taken over.)
        sim.AI.Memory("blue").TakenOver = true;
        Assert.True(AiTask.NeedsPort(sim.State, sim.Catalog, group) == "its air wing short", "no points needed: to a depot");
        var depots = sim.State.Definition.bases.Where(b => sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == "blue").ToList();
        foreach (BaseDefinition depot in depots)
        {
            BaseStock target = Logistics.TargetFor(sim.State, depot.id);
            target.ShipFuelT = Math.Max(target.ShipFuelT, 1000);
            sim.State.StockOf(depot.id).ShipFuelT = 0;
        }
        Assert.True(depots.Count > 0 && AiTask.NeedsPort(sim.State, sim.Catalog, group) != "its air wing short", "every depot starved: not sent to one for it");
    }

    // The new memory saves and loads as it was (the land units lost, the battalions ashore, the defenders off their port, a
    // beach contact's landing, a window's ships hit).
    public static void TheNewMemorySavesAndLoads()
    {
        CampaignSim sim = BaseDefenceTests.World();
        CampaignState state = sim.State;
        state.LandUnitsLost.Add(new LandUnitLoss { BaseId = "zhoushan", UnitIni = "pla_hy-2_launcher", Until = state.Now.AddHours(10) });
        state.Consolidating.Add(new Consolidation { ShipId = 7, BaseId = "fuzhou", Until = state.Now.AddDays(3) });
        state.Defending[42] = new BaseDefence { BaseId = "sasebo", LandingId = 43 };
        state.BeachContacts["1>fuzhou"] = state.Now;
        state.ApproachesUndefended["2>xiamen"] = state.Now.AddMinutes(30);
        state.HoldsSeen["3>keelung"] = state.Now;
        state.HoldsPaused.Add("3>keelung");
        state.StrikesTaken["fuzhou"] = new BaseStrikeWindow { Since = state.Now, Strikes = 1, ShipsHit = 0.1 };
        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "R1", CampaignTime = state.Now, PlayerSideId = state.PlayerSideId };
        string saved = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        Assert.True(loaded.LandUnitsLost.Single().UnitIni == "pla_hy-2_launcher" && loaded.Consolidating.Single().ShipId == 7 && loaded.Defending[42].LandingId == 43
                    && loaded.BeachContacts.ContainsKey("1>fuzhou") && loaded.ApproachesUndefended.ContainsKey("2>xiamen") && loaded.HoldsSeen.ContainsKey("3>keelung")
                    && loaded.HoldsPaused.Contains("3>keelung") && Math.Abs(loaded.StrikesTaken["fuzhou"].ShipsHit - 0.1) < 1e-9, "as it was");
    }

    // --- R1 follow-up fixes --------------------------------------------------------------------------------------------------

    // A warship parted from the landing (it avoided it, or they fought and parted) doesn't stop the clock; and a hold under way
    // isn't undone by the base's land units coming back: their losses are kept while it holds, and units back anyway don't
    // reset it nor bring a battle at the beach.
    public static void AHoldIsNeitherStalledByAPartedPicketNorUndone()
    {
        CampaignSim sim = BaseDefenceTests.World();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce arg = Named(sim, "ARG Tarawa");
        // (Its boats in port gone: the picket alone near the landing.)
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "fuzhou");
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        TestWorld.DestroyDefences(sim, "fuzhou");
        BaseDefenceTests.Off(sim, arg, "fuzhou");
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null, "(invading)");
        // ((Rework G3b) Our landing fights ashore now, every save: the hold here is an older save's, under way.)
        arg.Mission.HoldSince = sim.State.Now;
        for (int step = 0; step < 3; step++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(arg.Mission?.HoldSince != null, "(holding)");
        TaskForce picket = AtSea(sim, "red", "Picket", arg.Position, "wp_skr_krivak1");
        sim.State.Disengaged.Add(new Disengagement { A = arg.Id, B = picket.Id, Until = sim.State.Now.AddHours(3) });
        double toGo = Invasions.HoursToGo(arg.Mission.HoldSince.Value, sim.State.Now);
        foreach (LandUnitLoss loss in sim.State.LandUnitsLost)
            loss.Until = sim.State.Now.AddMinutes(5);
        for (int step = 0; step < 6; step++)
        {
            TestWorld.Pass(sim);
            picket.Position = arg.Position;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        double now = Invasions.HoursToGo(arg.Mission.HoldSince.Value, sim.State.Now);
        Assert.True(toGo - now > 0.9 && sim.Invasions.StateOf(arg, fuzhou, arg.Mission.HoldSince) == Invasions.HoldState.Running,
                    $"a picket parted from the landing: the clock runs ({toGo:0.00} h to go, then {now:0.00}; {string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains("is stopped")).Select(m => m.Text))})");
        Assert.True(sim.State.LandUnitsLost.Count > 0 && sim.Invasions.LandUnitsLeft(fuzhou) == 0, "its losses kept from expiring while the hold runs");
        sim.State.LandUnitsLost.Clear();
        DateTime since = arg.Mission.HoldSince.Value;
        for (int step = 0; step < 3; step++)
        {
            Assert.True(sim.State.PendingEngagement?.Landing?.Beach != true, "no battle at the beach under way");
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.Invasions.LandUnitsLeft(fuzhou) > 0 && arg.Mission?.HoldSince == since, "units back all the same: the hold goes on as it was");
    }

    // A landing's approach is defended by the land units of the airfields its port supplies too (LandUnitsLeft): a contact.
    public static void TheSuppliedAirfieldsLandUnitsDefendTheApproach()
    {
        CampaignSim sim = AssaultWorld(c =>
        {
            c.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
            c.ground.garrisonSize["AirBase"] = new GarrisonSize { airDefence = 2, troops = 0 };
            c.ground.garrisonSize["Port"] = new GarrisonSize { airDefence = 0, troops = 0 };
            c.bases.Add(new BaseDefinition { id = "far_strip", name = "Far Strip", side = "red", nation = "China", kind = BaseKind.AirBase, lat = 26.6, lon = 119.0, port = "fuzhou" });
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "fuzhou");
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        Assert.True(sim.Invasions.DefendersOf(fuzhou).Count == 0 && sim.Invasions.LandUnitsLeft(fuzhou) > 0, "(none at Fuzhou itself, some at the airfield it supplies)");
        TaskForce arg = Named(sim, "ARG Tarawa");
        BaseDefenceTests.Off(sim, arg, "fuzhou");
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null, "(invading)");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingEngagement?.Landing?.Approach == true, "its approach is fought");
    }

    // An AI landing gives the beach up: nothing left that can hit its defences ashore, three battles there in a row that
    // destroyed nothing, or a day there without its hold beginning; a battle at the beach that destroys some starts the count
    // again.
    public static void AnAiLandingGivesTheBeachUp()
    {
        foreach (string why in new[] { "weapons", "fruitless", "day" })
        {
            CampaignSim sim = BaseDefenceTests.World();
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            TaskForce landing = AtSea(sim, "red", "Landing", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
            if (why != "weapons")
                foreach (Hull ship in landing.Ships)
                    Logistics.Fill(ship, sim.Catalog.Ship(ship.UnitIni));
            BaseDefenceTests.Out(sim, landing, "sasebo", 10);
            var task = new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "sasebo" };
            BaseDefenceTests.Red(sim).Tasks.Add(task);
            sim.State.AssaultsMet.Add($"{landing.Id}>sasebo");
            if (why == "fruitless")
                task.FruitlessBeaches = Invasions.FruitlessBeachesMost;
            if (why == "day")
                task.BeachSince = sim.State.Now.AddHours(-Invasions.BeachMostHours - 1);
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(task.Homeward || !BaseDefenceTests.Red(sim).Tasks.Contains(task), $"{why}: it turns home");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains("turns away")), $"{why}: we are told");
        }

        CampaignSim fought = BaseDefenceTests.World();
        fought.AI.Memory("red").NextPlan = fought.AI.Memory("red").NextReact = DateTime.MaxValue;
        TaskForce group = AtSea(fought, "red", "Landing", new GeoPoint(31.0, 127.5), "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        BaseDefenceTests.Out(fought, group, "sasebo", 10);
        var beachTask = new InvasionTask { Id = fought.State.NextId(), MoverId = group.Id, BaseId = "sasebo" };
        BaseDefenceTests.Red(fought).Tasks.Add(beachTask);
        BattlePlan Beach() => fought.Battles.Plan(new Engagement { Id = fought.State.NextId(), Point = group.Position, At = fought.State.Now, PlayerSideId = "blue", EnemySideId = "red",
            Landing = new Landing { BaseId = "sasebo", TaskForceId = group.Id, AttackerSideId = "red", Approach = true, Beach = true } }, new Deployment());
        fought.Battles.Apply(Beach(), new HashSet<string>(), 1);
        Assert.True(beachTask.FruitlessBeaches == 1, "a battle at the beach that destroyed nothing ashore: one");
        BattlePlan hit = Beach();
        fought.Battles.Apply(hit, new HashSet<string> { hit.Units.First(u => u.Kind == BattleUnitKind.Land && u.Objective).Tag }, 1);
        Assert.True(beachTask.FruitlessBeaches == 0, "one that destroyed some: the count starts again");
    }

    // A step that fails once its groups have begun to move keeps its time (moving and burning fuel again would do them twice).
    public static void AStepFailingAfterTheMoveKeepsItsTime()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.AI.Memory("red").Tasks.Clear();
        TaskForce desron = Named(sim, "DESRON 15");
        sim.State.TaskForces.RemoveAll(t => t.AtSea && t != desron);
        if (!desron.AtSea)
            sim.Orders.Sortie(desron);
        // (Its way out of port behind it: Orders.Sortie's hold at the egress, R3, isn't what this is about.)
        desron.LeavingPortUntil = default;
        sim.Orders.SetCourse(desron, GeoPoint.Offset(desron.Position, 90, 100), append: false);
        GeoPoint start = desron.Position;
        DateTime before = sim.State.Now;
        // (A broken disengagement: met only when contacts are looked for, after the groups have moved.)
        sim.State.Disengaged.Add(null);
        bool threw = false;
        try
        {
            // ((Rework A) Steps of 2 min, 10 before: at 6x a 10 min step ran past the sea route's first turn.)
            sim.Advance(before.AddMinutes(2));
        }
        catch (Exception)
        {
            threw = true;
        }
        sim.State.Disengaged.RemoveAll(d => d == null);
        Assert.True(threw && sim.State.Now == before.AddMinutes(2) && GeoPoint.DistanceNm(start, desron.Position) > 0.5, $"failed after moving: its time kept ({sim.State.Now:HH:mm})");
        double moved = GeoPoint.DistanceNm(start, desron.Position);
        sim.Advance(before.AddMinutes(4));
        Assert.True(Math.Abs(GeoPoint.DistanceNm(start, desron.Position) - 2 * moved) < 0.5,
                    $"the next step moves it on once, not twice ({moved:0.0} nm, then {GeoPoint.DistanceNm(start, desron.Position):0.0})");
    }

    // A landing's approach with nothing to fight it is taken as undefended for 30 min, not looked at again every step.
    public static void AnUndefendedApproachIsRemembered()
    {
        CampaignSim sim = AssaultWorld();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "fuzhou");
        TaskForce arg = Named(sim, "ARG Tarawa");
        BaseDefenceTests.Off(sim, arg, "fuzhou");
        Assert.True(sim.Missions.Invade(arg, sim.State.Definition.Base("fuzhou")) == null, "(invading)");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.PendingEngagement == null && sim.State.ApproachesUndefended.TryGetValue($"{arg.Id}>fuzhou", out DateTime until)
                    && Math.Abs((until - sim.State.Now).TotalMinutes - Invasions.UndefendedMinutes) < 1.01, "undefended: remembered for 30 min");
    }
}
