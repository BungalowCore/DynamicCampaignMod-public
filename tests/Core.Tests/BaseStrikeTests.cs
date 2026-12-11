using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Air strikes on bases (0.22: both sides, air bases and ports; a simple airfield strike that damages runways
// (readiness penalty) and kills parked airframes by ratio; ships in port get a small chance of being hit; the aircraft need
// an appropriate loadout, and it is auto-resolved only; Sim/BaseStrikes).
internal static class BaseStrikeTests
{
    // The test world with the B-52s' and Tu-16s' StrikeHeavy (FixedCatalog.HeavyStrike: 12 bombs of Power 28) and each
    // nation's defences ashore (anti-ship batteries, SAM sites, troops with AA guns); nothing at sea. `test` runs in it; the
    // loadouts are the test's alone (`loadouts`: others in their place).
    private static void InWorld(Action<CampaignSim> test, Func<string, LoadoutSpec[]> loadouts = null)
    {
        FixedCatalog.ExtraLoadouts = loadouts ?? FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim sim = TestWorld.NewSim(campaign =>
            {
                campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher", "pla_hy-1_launcher" };
                campaign.ground.garrisons["US"] = new List<string> { "usa_spa_m110a1", "usa_spa_m109a2" };
                campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
                campaign.ground.airDefence["US"] = new List<string> { "usa_sam_site_nike_hercules" };
                campaign.ground.troops["China"] = new List<string> { "pla_lt_type_63", "pla_aaa_type65", "pla_apc_type63" };
                campaign.ground.troops["US"] = new List<string> { "usa_mbt_m60", "usa_aaa_vulcan", "usa_apc_m113" };
                // (The Amphibious Group's lift: 6 battalions, a landing the AI can make.)
                campaign.ground.lift["wp_bdk_ivan_rogov"] = 2;
                campaign.ground.lift["wp_bdk_ropucha"] = 2;
            });
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // Four of the 43rd Bomb Wing's B-52s, based at Kadena for the test, in the air `nm` from `baseId` with `loadout` (StrikeHeavy:
    // 12 bombs each; LandAttack: 12 Tomahawks each, 675 nm, at least 40, 550 kn; else 12 air-to-air missiles).
    private static Flight Bombers(CampaignSim sim, string baseId, double nm, string loadout = "StrikeHeavy", int count = 4)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        wing.BaseId = "kadena";
        GeoPoint at = sim.State.Position(sim.State.Definition.Base(baseId));
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = $"Buff {sim.State.Flights.Count + 1}", SideId = "blue", Nation = "US", SquadronId = wing.Id, UnitIni = "usaf_b-52g",
            LoadoutName = loadout, Position = GeoPoint.Offset(at, 90, nm), SpeedKnots = 450, FuelNm = 1200, MaxFuelNm = 1200,
        };
        foreach (Airframe a in wing.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(count))
        {
            a.Status = AirframeStatus.Airborne;
            flight.Airframes.Add(a);
        }
        flight.Weapons[loadout == "StrikeHeavy" ? "bomb" : loadout == "LandAttack" ? "tlam" : "aam"] = 12 * flight.Airframes.Count;
        sim.State.Flights.Add(flight);
        return flight;
    }

    private static void Full(CampaignSim sim, string baseId)
    {
        foreach (BaseDefinition b in sim.Invasions.Place(sim.State.Definition.Base(baseId)))
        {
            sim.State.StockOf(b.id).Clear();
            sim.State.StockOf(b.id).Add(sim.State.TargetOf(b.id));
        }
    }

    // (A runway out from 0 by the window's weight, no 12 h floor: a token strike an hour or two,
    // 24 h at 500, the 48 h maximum at FullPower; WeightForRunway its exact inverse. Parked aircraft: a light strike where it was
    // (about 3 % at 200), a heavy one worth flying (about 12 % at 1,000, 25 % at 4,000).)
    public static void RunwayHoursFromZeroAndHeavyStrikesKillMoreParked()
    {
        Assert.True(BaseStrikes.RunwayHours(0) == 0 && BaseStrikes.RunwayHours(40) < 2 && Math.Abs(BaseStrikes.RunwayHours(500) - 24) < 1e-9
                    && BaseStrikes.RunwayHours(1000) == 48 && BaseStrikes.RunwayHours(5000) == 48,
                    $"0, {BaseStrikes.RunwayHours(40):0.0} h for a token 40, 24 h at 500, 48 h at 1,000 and beyond");
        foreach (double hours in new[] { 1.0, 12, 24, 47 })
            Assert.True(Math.Abs(BaseStrikes.RunwayHours(BaseStrikes.WeightForRunway(hours)) - hours) < 1e-9, $"WeightForRunway the inverse at {hours} h");
        double light = BaseStrikes.ParkedShare(200), medium = BaseStrikes.ParkedShare(1000), heavy = BaseStrikes.ParkedShare(4000);
        Assert.True(light > 0.028 && light < 0.034 && medium > 0.11 && medium < 0.13 && heavy > 0.24 && heavy < 0.26 && BaseStrikes.ParkedShare(1e9) <= BaseStrikes.ParkedMost,
                    $"parked: {light:P1} at 200, {medium:P1} at 1,000, {heavy:P1} at 4,000");
    }

    // Over an enemy airfield the strike is resolved at once: its runway out for up to 48 h (its aircraft twice as long to arm),
    // parked aircraft destroyed by the weight that got through its batteries, our bombs spent and the flight home; points
    // and renown as a battle's, a report.
    public static void AStrikeWrecksARunwayAndParkedAircraft()
    {
        InWorld(sim =>
        {
            Full(sim, "longtian");
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Squadron fighters = sim.State.Squadrons.First(s => s.BaseId == "longtian");
            int parked = fighters.Airframes.Count, points = sim.State.PointsOf("blue"), stored = sim.Invasions.StoredAt(longtian).Count;
            Flight flight = Bombers(sim, "longtian", 3);
            Assert.True(sim.Missions.StrikeBase(flight, longtian) == null, "strike ordered");
            Assert.True(sim.State.RunwayDamagedUntil.TryGetValue("longtian", out DateTime until)
                        && (until - sim.State.Now).TotalHours > 0 && (until - sim.State.Now).TotalHours <= BaseStrikes.RunwayMaxHours + 0.01,
                        "its runway out for up to 48 h");
            Assert.True(BaseStrikes.TurnaroundFactor(sim.State, "longtian") == BaseStrikes.RunwayFactor && BaseStrikes.TurnaroundFactor(sim.State, "liuting") == 1,
                        "its aircraft slower to arm and turn round, not another field's");
            BaseStrikeWindow window = sim.State.StrikesTaken.Values.Single();
            Assert.True(window.Strikes == 1 && window.Weight > 0 && Math.Abs(window.Killed - BaseStrikes.ParkedShare(window.Weight)) < 1e-9
                        && window.Killed <= BaseStrikes.ParkedMost, $"its share of the parked aircraft by the weight through (at most {BaseStrikes.ParkedMost:P0}: {window.Killed:P1})");
            Assert.True(Math.Abs((until - sim.State.Now).TotalHours - BaseStrikes.RunwayHours(window.Weight)) < 0.01, "(AIR-1) out by the weight that landed");
            Assert.True(parked - fighters.Airframes.Count <= parked * 0.5, $"parked aircraft destroyed ({parked - fighters.Airframes.Count} of {parked})");
            Assert.True(sim.State.Flights.Contains(flight) && flight.Returning && flight.Weapons["bomb"] == 0, "its bombs spent, home");
            // (Aircraft that reach the base without being intercepted strike it successfully and at first took no losses; then
            // 3-5 % per SAM per aircraft shot down, the damage based on the number of aircraft raiding and their type) Its SAM sites (not its AA guns)
            // may shoot some down, scored as a battle's losses; the load of those through lands.
            Assert.True(sim.Strikes.SamsOver(longtian) >= 2 && sim.Invasions.DefendersOf(longtian).Any(u => Invasions.SamSite(u)), $"(the field has SAM sites: {sim.Strikes.SamsOver(longtian)})");
            int downed = 4 - flight.Airframes.Count;
            Assert.True(Math.Abs(window.Weight - flight.Airframes.Count * 12 * 28) < 1e-6, $"the load of those through landed ({flight.Airframes.Count} aircraft, {window.Weight:0})");
            BattleReport report = sim.State.Reports.Last();
            Assert.True(report.Strike != null && report.Strike.StartsWith("Air strike on Longtian") && report.Sides["blue"].Lost.Count == downed
                        && report.Sides["red"].Lost.Count == parked - fighters.Airframes.Count + stored - sim.Invasions.StoredAt(longtian).Count,
                        $"a report: {report.Strike}");
            Assert.True(parked == fighters.Airframes.Count || sim.State.PointsOf("blue") > points, "points for what it destroyed");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.StartsWith("Air strike on Longtian")), "the enemy told");

            // A red squadron arming there now takes twice as long.
            Airframe ready = fighters.Airframes.FirstOrDefault(a => a.Status == AirframeStatus.Ready);
            if (ready != null)
            {
                PendingFlight arming = sim.Air.Prepare(fighters, ready.UnitIni, "AirToAir", 1, "Test 1", launchWhenReady: false, out _);
                Assert.True(arming == null || Math.Abs((arming.ReadyAt - sim.State.Now).TotalMinutes - 2 * 15) < 0.01, "arming twice as long");
            }
        });
    }

    // Only a strike loadout with weapons for targets ashore, at an enemy base, within reach there and home.
    public static void AStrikeNeedsALoadoutAndReach()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian"), kadena = sim.State.Definition.Base("kadena");
            Flight fighters = Bombers(sim, "longtian", 50, loadout: "AirToAir");
            Assert.True(sim.Missions.StrikeBase(fighters, longtian)?.Contains("strike loadout") == true, "an air-to-air loadout: refused");
            Flight bombers = Bombers(sim, "longtian", 50);
            Assert.True(sim.Missions.StrikeBase(bombers, kadena)?.Contains("not the enemy's") == true, "one of our bases: refused");
            bombers.FuelNm = 300;
            Assert.True(sim.Missions.StrikeBase(bombers, longtian)?.Contains("out of") == true, "out of reach there and home: refused");
            bombers.FuelNm = 1200;
            Assert.True(sim.Missions.StrikeBase(bombers, longtian) == null && bombers.Mission?.Kind == MissionKind.StrikeBase && bombers.Route.Count == 1,
                        "in reach: it flies there");
            Assert.True(!sim.State.RunwayDamagedUntil.ContainsKey("longtian"), "(not there yet)");
        });
    }

    // Ships in port have a small chance each of being hit: over a few strikes on Fuzhou, its missile boats are hit (damaged
    // or sunk), never all of them every time.
    public static void ShipsInPortMayBeHit()
    {
        InWorld(sim =>
        {
            TaskForce boats = sim.State.TaskForces.First(t => t.Name == "Fujian Missile Boat Squadron");
            // (Forty boats in port, so that the day's share shows: before, the roll was a strike's, so eight small
            // strikes hit eight times as many as one; now the window's, ShipHit of them at most in all.)
            while (boats.Ships.Count < 40)
                boats.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = boats.Ships[0].UnitIni, Name = $"Boat {boats.Ships.Count}", Fuel = 1 });
            List<Hull> all = boats.Ships.ToList();
            int ships = boats.Ships.Count;
            BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
            sim.State.StockOf("fuzhou").Clear();
            sim.State.StockOf("longtian").Clear();
            // (No air defence there: the bombers get through, strike after strike.)
            sim.State.Definition.ground.airDefence.Clear();
            sim.State.Definition.ground.troops.Clear();
            sim.State.Defenders.Clear();
            for (int i = 0; i < 8; i++)
            {
                foreach (Airframe a in sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").Airframes)
                    a.Status = AirframeStatus.Ready;
                sim.State.Flights.Clear();
                Flight flight = Bombers(sim, "fuzhou", 2);
                Assert.True(sim.Missions.StrikeBase(flight, fuzhou) == null, $"strike {i + 1}");
            }
            int hit = all.Count(s => !boats.Ships.Contains(s) || s.Damage > 0);
            BaseStrikeWindow window = sim.State.StrikesTaken.Values.Single();
            Assert.True(hit >= 1 && hit <= 15, $"the boats in port were hit, about the day's share ({hit} of {ships}; {BaseStrikes.ShipHit:P0} at most expected)");
            Assert.True(Math.Abs(window.ShipsHit - BaseStrikes.ShipHit) < 1e-9, $"the window's share in all: {window.ShipsHit:P1}");
        });
    }

    // (0.22: 3-5 % per SAM per aircraft shot down, the damage based on the number of aircraft
    // raiding and their type, the same limits kept) Over a field with SAM sites, of a large raid about SamShotShare per SAM
    // per aircraft is shot down (scored; the AI's strikes learn of it); with none, none; a SAM site of another base whose reach
    // covers the field counts, one out of its reach not. ((1.0.1 package 7, SAMs "real") About what the defence model expects (BaseStrikes.ExpectedLosses: the
    // sites' channels, rounds and reach), no longer a flat SamShotShare.)
    public static void SamSitesShootSomeRaidersDown()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Full(sim, "longtian");
            int sams = sim.Strikes.SamsOver(longtian);
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            while (wing.Airframes.Count < 60)
                wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_b-52g", Status = AirframeStatus.Ready });
            Flight flight = Bombers(sim, "longtian", 3, count: 60);
            int raiders = flight.Airframes.Count;
            double expected = sim.Strikes.ExpectedLosses(longtian, flight.Position, flight.UnitIni, flight.LoadoutName, raiders);
            // ((1.0.3, B1, "1. Log, then tune") One block in the game's log: each site, its shots, its chance and factors, its kills.)
            var logged = new List<string>();
            BaseStrikes.SamLog = logged.Add;
            try
            {
                Assert.True(sim.Missions.StrikeBase(flight, longtian) == null, "strike ordered");
            }
            finally
            {
                BaseStrikes.SamLog = null;
            }
            int downed = raiders - flight.Airframes.Count;
            Assert.True(logged.Count == 1 && logged[0].StartsWith("SAMs: air strike by", StringComparison.Ordinal) && logged[0].Contains($"{downed} of {raiders} down")
                        && logged[0].Contains("Pk ") && logged[0].Contains("× jam ") && logged[0].Split('\n').Length == 1 + sams, string.Join(" | ", logged));
            Assert.True(sams > 0 && downed >= expected * 0.3 && downed <= expected * 2 + 2, $"{downed} of {raiders} shot down by {sams} SAM sites (about {expected:0.0} expected)");
            Assert.True(wing.Airframes.Count == 60 - downed && sim.State.Reports.Last().Sides["blue"].Lost.Count == downed && sim.State.Reports.Last().Sides["red"].ValueDestroyed > 0,
                        "lost from the squadron, scored for the defender");
            Assert.True(Math.Abs(sim.State.StrikesTaken.Values.Single().Weight - flight.Airframes.Count * 12 * 28) < 1e-6, "the weight of those through only");

            // No SAM sites: none shot down. (They are stored.)
            sim.State.Definition.ground.airDefence.Clear();
            foreach (var store in sim.State.Defenders.Values)
                store.RemoveAll(d => Invasions.SamSite(d.UnitIni));
            Assert.True(sim.Strikes.SamsOver(longtian) == 0, "no SAM sites, nothing over it");
            // A Nike Hercules (70 nm) reaches over a field 50 nm off its base; an SA-2 (25 nm) doesn't.
            Assert.True(Invasions.LandReachNm("usa_sam_site_nike_hercules").AawNm == 70 && Invasions.LandReachNm("wp_sam_site_sa-2").AawNm == 25
                        && Invasions.LandReachNm("wp_sa-8_launcher").AawNm == 6 && Invasions.LandReachNm("pla_aaa_type65").AawNm == Invasions.AaaRangeNm
                        && !Invasions.SamSite("pla_aaa_type65"), "SAM reach by class; AA guns are no SAM sites");
        });
    }

    // The enemy strikes our airfields near the target of its landing (0.22: the AI strikes fields before its landings):
    // a landing under way on Keelung, its Tu-16s with a strike loadout at Longtian, Ching Chuan Kang struck.
    // ((Rework P6, A2) The game master off: the strikes before a landing belong to the commander's own landings
    // (Commander.Invade), which run only for a side the game master doesn't run for; a game master's side lands by
    // EnemyLandings.Plan with no strikes before it, EnemyLandingPlanTests.)
    public static void TheEnemyStrikesFieldsBeforeItsLanding()
    {
        InWorld(sim =>
        {
            sim.State.Definition.ai.gameMaster = false;
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            badgers.BaseId = "longtian";
            sim.State.StockOf("longtian").Add("Bomb", 500);
            sim.State.StockOf("longtian").JetFuelT += 1000;
            // (0.22 R4b: only a field it knows aircraft at, the losing experiment's empty fields: the 18th TFW at Ching Chuan Kang.)
            sim.State.Squadrons.First(s => s.Name == "18th TFW").BaseId = "ching_chuan_kang";
            // (Its strikes for their own sake, on a field it knows aircraft at, not yet due: only the landing's are asked about.)
            BaseDefenceTests.Red(sim).LastBaseStrike = sim.State.Now;
            DailyStrikeTests.AnyTimeToday(sim);
            TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
            BaseDefenceTests.Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "keelung" });
            // (Not while the landing waits in port: it would give it away.)
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(!BaseDefenceTests.Red(sim).Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase), "no strike while the landing is in port");
            sim.Orders.Sortie(landing);
            if (!BaseDefenceTests.Red(sim).Tasks.Any(t => t.MoverId == landing.Id))
                BaseDefenceTests.Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "keelung" });
            // (Every type in the test's catalogue flies air-to-air too: its first plan sent a pair of the Tu-16s on a fighter
            // patrol. Stood down, so the squadron is free for the strike.)
            BaseDefenceTests.Red(sim).Tasks.RemoveAll(t => t is AirMissionTask a && a.SquadronId == badgers.Id);
            foreach (PendingFlight arming in sim.State.PendingFlights.Where(p => p.SquadronId == badgers.Id).ToList())
                sim.Air.Cancel(arming);
            BaseDefenceTests.Red(sim).SquadronFlew.Remove(badgers.Id);
            BaseDefenceTests.Red(sim).NextPlan = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            AirMissionTask strike = BaseDefenceTests.Red(sim).Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.StrikeBase);
            Assert.True(strike != null && strike.SquadronId == badgers.Id && BaseStrikes.StrikeLoadout(strike.LoadoutName) && strike.Count >= Commander.StrikeBaseLeast,
                        $"a strike on a base planned once it has sailed ({strike?.BaseId}, {strike?.Count} aircraft; landing at sea {landing.AtSea}; tasks: {string.Join(" | ", BaseDefenceTests.Red(sim).Tasks.Select(t => t.GetType().Name + ":" + t.Describe(sim.State)))})");
            Assert.True(BaseDefenceTests.Red(sim).Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Escort && t.TargetId == 0
                                                                                         && GeoPoint.DistanceNm(t.Point, strike.Point) < 1), "fighters sweep over the field ahead of it");
            BaseDefinition target = sim.State.Definition.Base(strike.BaseId);
            Assert.True(target.kind == BaseKind.AirBase && sim.State.OwnerOf(target.id) == "blue"
                        && GeoPoint.DistanceNm(sim.State.Position(target), sim.State.Position(sim.State.Definition.Base("keelung"))) <= Commander.LandingFieldsNm,
                        $"one of our airfields near Keelung ({target.name})");
            for (int step = 0; step < 240 && !sim.State.RunwayDamagedUntil.ContainsKey(target.id); step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            Assert.True(sim.State.RunwayDamagedUntil.ContainsKey(target.id) || sim.State.Reports.Any(r => r.Strike?.Contains(target.name) == true),
                        $"{target.name} struck");
            Assert.True(BaseDefenceTests.Red(sim).StruckBases.ContainsKey(target.id), "remembered (not struck again for a while)");
        });
    }

    // ((1.0.1 package 7, a third of the missions; the pace's base-strike half must see strikes flown) The scene
    // above, its landing at sea: with the pace off a base strike is planned; with it on, none on a day that is no air day for red's base strikes,
    // one on a day that is.
    public static void TheAirPaceHoldsTheBaseStrikes()
    {
        bool was = AirPace.Enabled;
        try
        {
            bool Planned(bool paced, bool airDay)
            {
                bool planned = false;
                InWorld(sim =>
                {
                    AirPace.Enabled = paced;
                    if (paced)
                    {
                        bool on = AirPace.Enabled;
                        AirPace.Enabled = true;
                        DateTime day = Enumerable.Range(0, 60).Select(i => sim.State.Now.Date.AddDays(i)).First(d => AirPace.Day(sim.State, "red", Commander.BaseStrike, d) == airDay);
                        AirPace.Enabled = on;
                        sim.State.Now = day.AddHours(12);
                    }
                    sim.State.Definition.ai.gameMaster = false;
                    Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
                    badgers.BaseId = "longtian";
                    sim.State.StockOf("longtian").Add("Bomb", 500);
                    sim.State.StockOf("longtian").JetFuelT += 1000;
                    sim.State.Squadrons.First(s => s.Name == "18th TFW").BaseId = "ching_chuan_kang";
                    BaseDefenceTests.Red(sim).LastBaseStrike = sim.State.Now;
                    DailyStrikeTests.AnyTimeToday(sim);
                    TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
                    sim.Orders.Sortie(landing);
                    BaseDefenceTests.Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "keelung" });
                    BaseDefenceTests.Red(sim).Tasks.RemoveAll(t => t is AirMissionTask a && a.SquadronId == badgers.Id);
                    foreach (PendingFlight arming in sim.State.PendingFlights.Where(p => p.SquadronId == badgers.Id).ToList())
                        sim.Air.Cancel(arming);
                    BaseDefenceTests.Red(sim).SquadronFlew.Remove(badgers.Id);
                    BaseDefenceTests.Red(sim).NextPlan = sim.State.Now;
                    sim.Advance(sim.State.Now.AddMinutes(1));
                    planned = BaseDefenceTests.Red(sim).Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.StrikeBase);
                });
                return planned;
            }
            Assert.True(Planned(paced: false, airDay: false), "the pace off: a base strike planned");
            Assert.True(!Planned(paced: true, airDay: false), "the pace on, no air day for base strikes: none");
            Assert.True(Planned(paced: true, airDay: true), "the pace on, an air day: a base strike planned");
        }
        finally
        {
            AirPace.Enabled = was;
        }
    }

    // (Split flights used to beat one big strike.) A place's strikes add up over a day: four single bombers in a
    // row destroy, in all, the same share of its parked aircraft as one strike of the four would (ParkedShare of the weight),
    // never more than ParkedMost a day; the runway is out for the day's weight, never beyond 48 h from now; the repeats earn
    // half the renown.
    public static void SplitStrikesGainNothing()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            sim.State.StockOf("longtian").Clear();
            // (No air defence there: every bomber gets through, the weights are the bombs'.)
            sim.State.Definition.ground.airDefence.Clear();
            sim.State.Definition.ground.troops.Clear();
            sim.State.Defenders.Clear();
            double weight = 0;
            for (int i = 0; i < 4; i++)
            {
                foreach (Airframe a in sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").Airframes)
                    a.Status = AirframeStatus.Ready;
                sim.State.Flights.Clear();
                Flight one = Bombers(sim, "longtian", 2, count: 1);
                Assert.True(sim.Missions.StrikeBase(one, longtian) == null, $"strike {i + 1}");
                BaseStrikeWindow w = sim.State.StrikesTaken.Values.Single();
                Assert.True(w.Weight >= weight && Math.Abs(w.Killed - BaseStrikes.ParkedShare(w.Weight)) < 1e-9 && w.Killed <= BaseStrikes.ParkedMost,
                            $"strike {i + 1}: the day's share by the day's weight ({w.Killed:P1} for {w.Weight:0})");
                weight = w.Weight;
                Assert.True((sim.State.RunwayDamagedUntil["longtian"] - sim.State.Now).TotalHours <= BaseStrikes.RunwayMaxHours + 0.01, "never beyond 48 h");
            }
            BaseStrikeWindow window = sim.State.StrikesTaken.Values.Single();
            Assert.True(window.Strikes == 4, "one window, four strikes");
            Assert.True(BaseStrikes.ParkedShare(window.Weight) <= BaseStrikes.ParkedMost && BaseStrikes.ParkedShare(1e9) <= BaseStrikes.ParkedMost, "a day's share capped");
        });
    }

    // (No contact is created unless the AI intercepts it before it reaches the port) A strike flight met by an
    // enemy patrol on its way makes an ordinary contact; nothing is struck meanwhile.
    public static void AStrikeInterceptedOnItsWayIsAContact()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Flight bombers = Bombers(sim, "longtian", 120);
            Assert.True(sim.Missions.StrikeBase(bombers, longtian) == null, "strike ordered");
            // A pair of the field's fighters on patrol 60 nm out, on the bombers' way in.
            Squadron fighters = sim.State.Squadrons.First(s => s.BaseId == "longtian");
            var patrol = new Flight
            {
                Id = sim.State.NextId(), Name = "Cap 1", SideId = "red", Nation = "China", SquadronId = fighters.Id, UnitIni = fighters.Airframes[0].UnitIni,
                LoadoutName = "AirToAir", Position = GeoPoint.Offset(sim.State.Position(longtian), 90, 60), SpeedKnots = 450, FuelNm = 1500, MaxFuelNm = 1500,
            };
            foreach (Airframe a in fighters.Airframes.Take(2))
            {
                a.Status = AirframeStatus.Airborne;
                patrol.Airframes.Add(a);
            }
            patrol.Weapons["aam"] = 8;
            sim.State.Flights.Add(patrol);
            for (int step = 0; step < 15 && sim.State.PendingEngagement == null; step++)
                sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(sim.State.PendingEngagement?.Contacts.Contains(bombers) == true, "an ordinary contact with the bombers");
            Assert.True(!sim.State.RunwayDamagedUntil.ContainsKey("longtian") && sim.State.StrikesTaken.Count == 0, "nothing struck meanwhile");
        });
    }

    // (A Tu-22 raid was held up by any aircraft nearby, even a P-3; armed ones only now) A patrol aircraft with no air-to-air
    // weapon on a base raid's way makes no contact, either side's raid; the raid flies on. A pair of fighters does (AStrikeInterceptedOnItsWayIsAContact).
    public static void AnUnarmedAircraftDoesNotStopABaseRaid()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Flight bombers = Bombers(sim, "longtian", 120);
            Assert.True(sim.Missions.StrikeBase(bombers, longtian) == null, "strike ordered");
            Squadron fighters = sim.State.Squadrons.First(s => s.BaseId == "longtian");
            var patrol = new Flight
            {
                Id = sim.State.NextId(), Name = "Bear 1", SideId = "red", Nation = "Soviet", SquadronId = fighters.Id, UnitIni = "wp_tu-142", LoadoutName = "ASW",
                Position = GeoPoint.Offset(sim.State.Position(longtian), 90, 60), SpeedKnots = 300, FuelNm = 3000, MaxFuelNm = 3000,
            };
            var airframe = new Airframe { Id = sim.State.NextId(), UnitIni = "wp_tu-142", Status = AirframeStatus.Airborne };
            fighters.Airframes.Add(airframe);
            patrol.Airframes.Add(airframe);
            sim.State.Flights.Add(patrol);
            Assert.True(sim.Battles.PassesUnarmed(bombers, patrol) && !sim.Battles.PassesUnarmed(patrol, bombers), "the raid passes the patrol aircraft");
            for (int step = 0; step < 15 && sim.State.PendingEngagement == null; step++)
                sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(sim.State.PendingEngagement?.Contacts.Contains(bombers) != true, "no contact with the bombers");
            patrol.LoadoutName = "AirToAir";
            patrol.Weapons["aam"] = 8;
            Assert.True(!sim.Battles.PassesUnarmed(bombers, patrol), "armed, it can stop it");
        });
    }

    // (0.23: just inside weapon range, with no cap) Bombs are let go over the base (5 nm); a stand-off missile at 90 %
    // of its range (the Tomahawk's 675 nm: 607.5, no cap), never inside its minimum; a bomb aboard brings the whole load over the base,
    // as a short missile does; weapons not for targets ashore, or spent, don't count.
    public static void ReleaseRangeFollowsTheWeapons()
    {
        var catalog = new FixedCatalog();
        double Release(params (string Ammo, int Count)[] load) => BaseStrikes.ReleaseNm(BaseStrikes.LandWeapons(load.Select(w => new KeyValuePair<string, int>(w.Ammo, w.Count)), catalog));
        WeaponSpec Missile(double rangeNm, double minNm) => new WeaponSpec { Key = "x", Category = AmmoCategory.Missile, Primary = "ASuW", Land = true, RangeNm = rangeNm, MinRangeNm = minNm };
        Assert.True(Release(("bomb", 12)) == BaseStrikes.OverNm, $"bombs over the base: {Release(("bomb", 12))}");
        Assert.True(Math.Abs(Release(("tlam", 8)) - 607.5) < 1e-9, $"Tomahawks at 90 % of their 675 nm, no cap: {Release(("tlam", 8))}");
        Assert.True(Release(("tlam", 8), ("bomb", 12)) == BaseStrikes.OverNm, "a bomb aboard: over the base");
        Assert.True(Math.Abs(Release(("tlam", 8), ("bomb", 0), ("aam", 4)) - 607.5) < 1e-9 && Release(("tlam", 0), ("aam", 4)) == BaseStrikes.OverNm,
                    "spent bombs and air-to-air missiles don't count");
        Assert.True(Math.Abs(BaseStrikes.ReleaseNm(new[] { Missile(160, 100) }) - 144) < 1e-9, "an AS-6 (100 to 160 nm) at 144 nm");
        Assert.True(BaseStrikes.ReleaseNm(new[] { Missile(105, 100) }) == 100, "never inside its minimum (100 to 105 nm: 100)");
        Assert.True(Math.Abs(BaseStrikes.ReleaseNm(new[] { Missile(13, 0.5) }) - 11.7) < 1e-9 && BaseStrikes.ReleaseNm(new[] { Missile(5, 0.5) }) == BaseStrikes.OverNm,
                    "a Maverick-like missile at 11.7 nm, a shorter one over the base");
        Assert.True(Math.Abs(BaseStrikes.ReleaseNm(new[] { Missile(160, 100), catalog.Weapon("tlam") }) - 144) < 1e-9
                    && BaseStrikes.NearestNm(new[] { Missile(160, 100), catalog.Weapon("tlam") }) == 100, "two missiles: the nearer release, outside both minimums");
        Assert.True(BaseStrikes.NearestNm(new[] { catalog.Weapon("tlam") }) == 40 && BaseStrikes.NearestNm(new[] { catalog.Weapon("bomb") }) == 0,
                    "the nearest it may let go: the Tomahawk's 40 nm, none for bombs");
    }

    // (0.23: aircraft striking a base release their weapons from where they can, and the weapons are
    // visible on the map travelling to the target; base defences on arrival) Four B-52s with 48 Tomahawks sent at Longtian
    // from 800 nm fly to their launch point, let go there (607.5 nm out) and turn home, whole; the missiles fly on as a salvo at the
    // Tomahawk's 550 kn and land some 66 minutes later. Only the missiles are fired at, by its SAM sites: no B-52 lost, those shot down
    // take their warheads off the weight, and the report says "launched from 608 nm, x of 48 missiles shot down". A much bigger salvo
    // loses about what the defence model expects of its missiles (ExpectedMissilesDown). From inside the Tomahawk's 40 nm minimum a flight first flies out of it.
    public static void AStandOffStrikeLetsGoAtItsRange()
    {
        InWorld(sim =>
        {
            Full(sim, "longtian");
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            GeoPoint at = sim.State.Position(longtian);
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            Flight flight = Bombers(sim, "longtian", 800, loadout: "LandAttack");
            flight.FuelNm = flight.MaxFuelNm = 3000;
            int aircraft = wing.Airframes.Count;
            Assert.True(sim.Missions.StrikeBase(flight, longtian) == null && sim.State.Salvos.Count == 0, "strike ordered, nothing let go yet");
            Assert.True(flight.Route.Count == 1 && Math.Abs(GeoPoint.DistanceNm(flight.Route[0].Point, at) - 607.5) < 0.5, "it flies to its launch point, 607.5 nm out");
            Salvo salvo = null;
            for (int step = 0; step < 60 && salvo == null; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
                salvo = sim.State.Salvos.FirstOrDefault();
            }
            double launchNm = salvo == null ? 0 : GeoPoint.DistanceNm(salvo.LaunchedFrom, at);
            Assert.True(salvo != null && launchNm >= 607.5 - 1 && launchNm <= 607.5 + BaseStrikes.ReleaseSlackNm + 0.01, $"let go at its range ({launchNm:0.0} nm)");
            Assert.True(salvo.SideId == "blue" && salvo.Weapon == "tlam" && salvo.Count == 48 && salvo.SpeedKnots == 550 && SalvoView.Known(sim.State, salvo) && salvo.BaseId == "longtian"
                        && salvo.LaunchedAt == sim.State.Now, "a salvo of its 48 Tomahawks at the Tomahawk's speed, on our map");
            Assert.True(flight.Returning && flight.Mission == null && flight.Weapons["tlam"] == 0 && flight.Airframes.Count == 4, "the raiders home, whole, their missiles spent");
            Assert.True(!sim.State.StrikesTaken.ContainsKey("longtian") && sim.State.Movers.All(m => !(m is Salvo)), "nothing struck yet; the salvo no mover of the map's");
            // (Saved in flight, it is read back as it was: CampaignState.Salvos, additive in format 2.)
            CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name }),
                                                     sim.State.Definition, out _, out string refused);
            Salvo kept = loaded?.Salvos.SingleOrDefault();
            Assert.True(kept != null && kept.Count == 48 && kept.Weapon == "tlam" && kept.BaseId == "longtian" && kept.Route.Count == 1 && kept.LaunchedAt == salvo.LaunchedAt
                        && GeoPoint.DistanceNm(kept.Position, salvo.Position) < 1e-6, $"saved and read back ({refused})");
            DateTime launched = sim.State.Now;
            int samsThen = sim.Strikes.SamsOver(longtian);
            for (int step = 0; step < 90 && sim.State.Salvos.Count > 0; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            double minutes = (sim.State.Now - launched).TotalMinutes, expected = launchNm / 550 * 60;
            Assert.True(sim.State.Salvos.Count == 0 && Math.Abs(minutes - expected) <= 1.5, $"over the base at the missile's speed ({minutes:0} min, {expected:0.0} expected)");
            BattleReport report = sim.State.Reports.Last();
            BaseStrikeWindow window = sim.State.StrikesTaken.Values.Single();
            double shot = 48 - window.Weight / 64;
            Assert.True(Math.Abs(shot - Math.Round(shot)) < 1e-9 && shot >= 0 && report.Strike != null && report.Strike.StartsWith("Air strike on Longtian")
                        && report.Strike.Contains($"tlam launched from {launchNm:N0} nm, {shot:0} of 48 missiles shot down ({samsThen} SAM sites fired)"),
                        $"the missiles shot down take their warheads off ({shot} shot down): {report.Strike}");
            Assert.True(wing.Airframes.Count == aircraft && report.Sides["blue"].Lost.Count == 0 && report.Sides["blue"].Present.SingleOrDefault()?.Contains("4 aircraft") == true && sim.State.RunwayDamagedUntil.ContainsKey("longtian"),
                        $"no raider lost, its runway out ({wing.Airframes.Count} of {aircraft} aircraft; lost {report.Sides["blue"].Lost.Count}, present {string.Join(", ", report.Sides["blue"].Present)})");

            // A much bigger salvo: about what the defence model expects of its missiles shot down (ExpectedMissilesDown).
            int sams = sim.Strikes.SamsOver(longtian);
            Flight big = Bombers(sim, "longtian", 300, loadout: "LandAttack", count: 2);
            big.Weapons["tlam"] = 600;
            double before = window.Weight;
            sim.Strikes.Release(big, longtian);
            Salvo many = sim.State.Salvos.Single();
            Assert.True(GeoPoint.DistanceNm(many.LaunchedFrom, at) < 301 && big.Returning, "let go where it was, within its range");
            double likely = sim.Strikes.ExpectedMissilesDown(longtian, many.LaunchedFrom, many.Weapon, 600);
            sim.Strikes.Arrive(many);
            double down = 600 - (window.Weight - before) / 64;
            Assert.True(sams > 0 && likely > 0 && down >= likely * 0.5 - 2 && down <= likely * 1.6 + 2, $"{down} of 600 shot down by {sams} SAM sites ({likely:0.0} likely)");
        });

        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            GeoPoint at = sim.State.Position(longtian);
            Flight flight = Bombers(sim, "longtian", 20, loadout: "LandAttack", count: 2);
            Assert.True(sim.Missions.StrikeBase(flight, longtian) == null && sim.State.Salvos.Count == 0, "inside its minimum: nothing let go");
            Assert.True(flight.Route.Count == 1 && GeoPoint.DistanceNm(flight.Route[0].Point, at) > 40, "it flies out first");
            for (int step = 0; step < 10 && sim.State.Salvos.Count == 0; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            Salvo salvo = sim.State.Salvos.SingleOrDefault();
            double nm = salvo == null ? 0 : GeoPoint.DistanceNm(salvo.LaunchedFrom, at);
            Assert.True(salvo != null && nm >= 40 && nm <= 40 + 2 * BaseStrikes.ReleaseSlackNm + 0.5, $"let go once out of it ({nm:0.0} nm)");
        });
    }

    // (0.23) B-52s that let their Tomahawks go at Longtian with no field of their side left to go home to: their mission
    // is over all the same (before, it was kept, and they flew on over Longtian to strike it with nothing aboard). A salvo whose
    // weapon is no longer in the catalogue (a save in flight, the game or a mod updated since) lands as missiles of the usual power.
    public static void AFlightThatLetGoIsDoneAndAnUnknownSalvoLands()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Flight flight = Bombers(sim, "longtian", 300, loadout: "LandAttack", count: 2);
            foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && sim.State.OwnerOf(b.id) == "blue").ToList())
                sim.State.BaseOwner[b.id] = "red";
            flight.Mission = new GroupMission { Kind = MissionKind.StrikeBase, BaseId = longtian.id, Point = sim.State.Position(longtian) };
            sim.Strikes.Release(flight, longtian);
            Assert.True(sim.State.Salvos.Count == 1 && !flight.Returning && flight.Mission == null,
                        $"let go, nowhere to go home to, its mission over ({flight.Mission?.Kind})");
            Salvo salvo = sim.State.Salvos.Single();
            salvo.Weapon = "gone_with_the_update";
            string done = sim.Strikes.Arrive(salvo);
            Assert.True(done != null && sim.State.Salvos.Count == 0 && sim.State.StrikesTaken.ContainsKey("longtian"), $"the unknown salvo lands: {done}");
        });
    }

    // (0.23) A strike's reach is to where it lets go: B-52s 900 nm east of Longtian, home at Kadena, with fuel for 580 nm
    // above their reserve can't bomb it (some 1,350 nm there and home) but can launch Tomahawks at it (to 607.5 nm out, and home: some
    // 460). The AI plans so too: its Tu-16s with Tomahawks at Qingdao-Liuting strike Kadena, beyond a third of their range (their
    // bombs' reach) but with their launch point within it; the fighters sweeping ahead of them go to that point, not over Kadena.
    public static void AStandOffStrikeReachCountsTheLaunchPoint()
    {
        InWorld(sim =>
        {
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            GeoPoint at = sim.State.Position(longtian);
            Flight bombers = Bombers(sim, "longtian", 900, count: 2);
            bombers.FuelNm = 580 + AirOperations.ReserveNm(bombers);
            Flight missiles = Bombers(sim, "longtian", 900, loadout: "LandAttack", count: 2);
            missiles.FuelNm = bombers.FuelNm;
            Assert.True(sim.Strikes.Refused(bombers, longtian)?.Contains("out of") == true, $"bombs: out of reach ({sim.Strikes.Refused(bombers, longtian)})");
            Assert.True(sim.Strikes.Refused(missiles, longtian) == null && sim.Missions.StrikeBase(missiles, longtian) == null
                        && Math.Abs(GeoPoint.DistanceNm(missiles.Route.Last().Point, at) - 607.5) < 0.5, "Tomahawks: in reach, to their launch point");
            missiles.FuelNm = 250;
            Assert.True(sim.Strikes.Refused(missiles, longtian)?.Contains("to where it launches its missiles (608 nm out)") == true,
                        $"short of its launch point and home, refused: {sim.Strikes.Refused(missiles, longtian)}");
        });

        InWorld(sim =>
        {
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            badgers.BaseId = "liuting";
            sim.State.StockOf("liuting").Add("LandAttack", 100);
            sim.State.StockOf("liuting").JetFuelT += 1000;
            // (Not reorganised: its forward basing would fly the squadron nearer the enemy first.)
            SideAiState red = BaseDefenceTests.Red(sim);
            red.LastBaseStrike = sim.State.Now.AddDays(-1);
            DailyStrikeTests.AnyTimeToday(sim);
            red.NextPlan = sim.State.Now;
            red.Reorganised = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
            AirMissionTask strike = red.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.StrikeBase);
            Assert.True(strike != null && strike.SquadronId == badgers.Id && strike.LoadoutName == "LandAttack",
                        $"a stand-off strike planned ({string.Join(" | ", red.Tasks.Select(t => t.Describe(sim.State)))})");
            GeoPoint field = sim.State.Position(sim.State.Definition.Base("liuting")), target = sim.State.Position(sim.State.Definition.Base(strike.BaseId));
            double radius = sim.Catalog.Aircraft("wp_tu-16k").RangeNm(sim.Catalog.Aircraft("wp_tu-16k").Loadout("LandAttack")) / 3;
            GeoPoint launch = BaseStrikes.LaunchPoint(target, field, 607.5, 40);
            Assert.True(GeoPoint.DistanceNm(field, target) > radius && GeoPoint.DistanceNm(field, launch) <= radius,
                        $"{strike.BaseId}: {GeoPoint.DistanceNm(field, target):0} nm off, beyond its bombs' {radius:0}; its launch point {GeoPoint.DistanceNm(field, launch):0} nm off");
            // (The fixture's SH-5s at Qingdao-Liuting fly air-to-air too: they sweep ahead of it.)
            List<AirMissionTask> escorts = red.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Escort && t.TargetId == 0).ToList();
            Assert.True(escorts.Count > 0 && escorts.All(e => e.BaseId == strike.BaseId && GeoPoint.DistanceNm(e.Point, launch) < 1),
                        $"its escort sweeps to its launch point ({string.Join(", ", escorts.Select(e => $"{GeoPoint.DistanceNm(e.Point, launch):0} nm from it"))})");
            // Up, it lets go there and turns home; its escort goes home with it.
            bool Home(AirMissionTask t) => sim.State.Flights.FirstOrDefault(f => f.Id == t.MoverId) is Flight f && f.Returning;
            for (int step = 0; step < 120 && !(Home(strike) && escorts.All(e => Home(e) || !red.Tasks.Contains(e))); step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            Assert.True(Home(strike) && sim.State.Salvos.Any(s => s.SideId == "red" && s.BaseId == strike.BaseId), "let go, home");
            Assert.True(escorts.Any(e => sim.State.Flights.FirstOrDefault(f => f.Id == e.MoverId)?.ReturnReason == "strike released")
                        && escorts.All(e => !red.Tasks.Contains(e) || sim.State.Flights.FirstOrDefault(f => f.Id == e.MoverId)?.ReturnReason == "strike released"),
                        $"its escort home with it ({string.Join(", ", escorts.Select(e => sim.State.Flights.FirstOrDefault(f => f.Id == e.MoverId)?.ReturnReason ?? "gone"))})");
        }, unit => unit.Contains("tu-16")
            ? new[] { new LoadoutSpec { Name = "LandAttack", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["tlam"] = 2 }, FuelKg = 20000 } }
            : new LoadoutSpec[0]);
    }

    // (0.23, both sides) Two Tu-16s with Tomahawks at Kadena, 750 nm off: the Raid inbound alert says when and how far out
    // they launch and when their missiles are over it ("Send fighters to meet them before they launch"); there they let go, the player
    // is told the missiles are inbound, and the salvo (on our map: no fog) lands on Kadena, its SAM sites firing at the missiles.
    public static void AStandOffRaidIsToldItsLaunch()
    {
        InWorld(sim =>
        {
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            badgers.BaseId = "longtian";
            BaseDefinition kadena = sim.State.Definition.Base("kadena");
            GeoPoint at = sim.State.Position(kadena);
            var raid = new Flight
            {
                Id = sim.State.NextId(), Name = "Badger 1", SideId = "red", Nation = "Soviet", SquadronId = badgers.Id, UnitIni = "wp_tu-16k", LoadoutName = "LandAttack",
                Position = GeoPoint.Offset(at, 270, 750), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
            };
            foreach (Airframe a in badgers.Airframes.Take(2))
            {
                a.Status = AirframeStatus.Airborne;
                raid.Airframes.Add(a);
            }
            raid.Weapons["tlam"] = 4;
            sim.State.Flights.Add(raid);
            Assert.True(sim.Missions.StrikeBase(raid, kadena) == null, "the raid flies at Kadena");
            sim.Strikes.WarnRaids();
            SideMessage alert = sim.State.Messages.LastOrDefault(m => m.SideId == "blue" && m.Raid);
            string launches = TimeText.At(sim.State.Now.AddHours((750 - 607.5) / 450), sim.State.Now), over = TimeText.At(sim.State.Now.AddHours((750 - 607.5) / 450 + 607.5 / 550), sim.State.Now);
            Assert.True(alert != null && alert.Text.Contains($"it launches its missiles about {launches}, ") && (alert.Text.Contains(", 607 nm out") || alert.Text.Contains(", 608 nm out"))
                        && alert.Text.Contains($"nm out, over it about {over}") && alert.Text.Contains("before they launch") && alert.Text.Contains("at the missiles"),
                        $"the alert gives its launch: {alert?.Text}");
            for (int step = 0; step < 40 && sim.State.Salvos.Count == 0; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            Salvo salvo = sim.State.Salvos.SingleOrDefault();
            Assert.True(salvo != null && salvo.SideId == "red" && salvo.Count == 4 && SalvoView.Known(sim.State, salvo) && raid.Returning, "let go, seen, the raid home");
            Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith("Missiles inbound: 4 tlam launched at Kadena AB")), "the missiles told inbound");
            for (int step = 0; step < 90 && sim.State.Salvos.Count > 0; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            BattleReport report = sim.State.Reports.LastOrDefault();
            Assert.True(sim.State.Salvos.Count == 0 && report?.StrikeOn == "Kadena AB" && report.Striker == "red" && report.Strike.Contains("of 4 missiles shot down")
                        && report.Sides["red"].Lost.Count == 0, $"Kadena struck by the missiles: {report?.Strike}");
        });
    }

    // (0.23: the weapon visible on the map travelling to the target; seen as the enemy's flights are, never
    // more) Under the fog, two Tu-16s let 4 Tomahawks go at Kadena from 600 nm east of it: the salvo is neither on our map nor told
    // until our radars there (200 nm for aircraft) see it; then it shows where seen, as "4 missiles", without base, time, line or
    // flag, and stays there between sweeps; Missiles inbound tells once how far off it is and when it is over Kadena. Within half
    // the radar's range it is identified ("4 × tlam"). Lost from sight, it stays where last seen, "(seen hh:mm)", fading. Ours show
    // whole: "24 × tlam → Longtian AB hh:mm", the line on to it, who launched them and the time left; so does the enemy's without
    // the fog.
    public static void AnEnemySalvoIsSeenAsItsFlightsAre()
    {
        InWorld(sim =>
        {
            sim.State.Definition.fogOfWar = true;
            Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
            BaseDefinition kadena = sim.State.Definition.Base("kadena");
            GeoPoint at = sim.State.Position(kadena);
            var raid = new Flight
            {
                Id = sim.State.NextId(), Name = "Badger 1", SideId = "red", Nation = "Soviet", SquadronId = badgers.Id, UnitIni = "wp_tu-16k", LoadoutName = "LandAttack",
                Position = GeoPoint.Offset(at, 90, 600), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
            };
            foreach (Airframe a in badgers.Airframes.Take(2))
            {
                a.Status = AirframeStatus.Airborne;
                raid.Airframes.Add(a);
            }
            raid.Weapons["tlam"] = 4;
            sim.State.Flights.Add(raid);
            sim.Strikes.Release(raid, kadena);
            Salvo salvo = sim.State.Salvos.Single();
            List<SideMessage> Inbound() => sim.State.Messages.Where(m => m.SideId == "blue" && m.Text.StartsWith("Missiles inbound")).ToList();
            sim.Strikes.WarnRaids();
            Assert.True(!SalvoView.Known(sim.State, salvo) && SalvoView.Of(sim.State, sim.Catalog, salvo) == null && Inbound().Count == 0,
                        "launched 600 nm out, unseen: neither on our map nor told");

            for (int step = 0; step < 120 && salvo.Sighting == null; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            SalvoView seen = SalvoView.Of(sim.State, sim.Catalog, salvo);
            double seenNm = salvo.Sighting == null ? 0 : GeoPoint.DistanceNm(salvo.Sighting.Position, at);
            // (White Beach's radar, 7 nm east of Kadena, sees it first; a sweep every 5 minutes, some 46 nm at 550 kn.)
            Assert.True(seen != null && sim.State.Salvos.Contains(salvo) && seenNm <= 208 && seenNm > 150, $"seen once our radars reach it ({seenNm:0} nm from Kadena)");
            string fields = seen == null ? "" : string.Join(" | ", seen.Fields.Select(f => $"{f.Label} {f.Value}"));
            Assert.True(seen.Label == "4 missiles" && seen.Title == "Enemy missiles" && seen.Target == null && seen.Nation == null && !salvo.Sighting.Identified
                        && !fields.Contains("Kadena") && !fields.Contains("tlam") && fields.Contains("Seen now"),
                        $"as an unidentified flight: no base, time, line nor flag ({seen.Label}: {fields})");
            string over = TimeText.At(sim.State.Now.AddHours(seenNm / 550), sim.State.Now);
            Assert.True(Inbound().Count == 1 && Inbound()[0].Text.StartsWith($"Missiles inbound: 4 missiles {seenNm:N0} nm from Kadena AB, over it about {over}.")
                        && Inbound()[0].Text.Contains("SAM site"), $"told once seen: how far off and when over it ({Inbound().FirstOrDefault()?.Text})");
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(1));
            Assert.True(GeoPoint.DistanceNm(SalvoView.ShownAt(sim.State, salvo), salvo.Sighting.Position) < 1e-9 && GeoPoint.DistanceNm(salvo.Position, salvo.Sighting.Position) > 5,
                        "between sweeps, shown where last seen, as a flight");

            for (int step = 0; step < 30 && !salvo.Sighting.Identified; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(1));
            }
            SalvoView identified = SalvoView.Of(sim.State, sim.Catalog, salvo);
            Assert.True(identified != null && sim.State.Salvos.Contains(salvo) && identified.Label == "4 × tlam" && identified.Nation == "Soviet" && identified.Target == null
                        && identified.Fields.Contains(("Missiles", "4 × tlam")) && GeoPoint.DistanceNm(salvo.Sighting.Position, at) <= 108 && Inbound().Count == 1,
                        $"identified within half the radar's range, told only once ({identified?.Label}, {GeoPoint.DistanceNm(salvo.Sighting.Position, at):0} nm)");
            salvo.Sighting.LastSeen = sim.State.Now.AddHours(-1);
            SalvoView lost = SalvoView.Of(sim.State, sim.Catalog, salvo);
            Assert.True(lost.Label == $"4 × tlam (seen {TimeText.At(salvo.Sighting.LastSeen, sim.State.Now)})" && lost.Visibility > 0 && lost.Visibility < 1
                        && lost.Fields.Any(f => f.Label == "Could be within"), $"lost from sight: where last seen, fading ({lost.Label}, {lost.Visibility:0.00})");

            // Ours, under the fog too: whole at once.
            Flight buffs = Bombers(sim, "longtian", 300, loadout: "LandAttack", count: 2);
            sim.Strikes.Release(buffs, sim.State.Definition.Base("longtian"));
            Salvo ours = sim.State.Salvos.Single(s => s.SideId == "blue");
            SalvoView mine = SalvoView.Of(sim.State, sim.Catalog, ours);
            double hours = GeoPoint.DistanceNm(ours.Position, sim.State.Position(sim.State.Definition.Base("longtian"))) / 550;
            Assert.True(mine != null && mine.Label == $"24 × tlam → Longtian AB {TimeText.At(sim.State.Now.AddMinutes(Math.Round(hours * 60)), sim.State.Now)}"
                        && mine.Target != null && mine.Nation == "US" && mine.Title == $"{buffs.Name}'s missiles" && mine.Visibility == 1
                        && mine.Fields.Contains(("Over it", TimeText.Countdown(sim.State.Now, hours))) && mine.Fields.Any(f => f.Label == "Launched by" && f.Value.StartsWith($"{buffs.Name}, 2 × ")),
                        $"ours whole ({mine?.Label}: {(mine == null ? "" : string.Join(" | ", mine.Fields.Select(f => $"{f.Label} {f.Value}")))})");
            Assert.True(Inbound().Count == 1, "ours told only to us, as launched");

            // Without the fog, the enemy's too.
            sim.State.Definition.fogOfWar = false;
            SalvoView open = SalvoView.Of(sim.State, sim.Catalog, salvo);
            Assert.True(open != null && open.Label.StartsWith("4 × tlam → Kadena AB ") && open.Target != null && open.Title == "Badger 1's missiles"
                        && GeoPoint.DistanceNm(open.Position, salvo.Position) < 1e-9, $"without the fog, whole: {open?.Label}");
        });
    }

    // ((1.0.1 package 7) Stand-off shooters inside its range engaged: B-52s letting their Tomahawks go 15 nm off Longtian,
    // inside its SA-2s' 25 nm, lose aircraft before they launch (told so, their missiles gone with them, the rest let go); from 300 nm, outside
    // every envelope, none is ever lost.)
    public static void ShootersInsideTheSitesReachAreEngaged()
    {
        InWorld(sim =>
        {
            Full(sim, "longtian");
            BaseDefinition longtian = sim.State.Definition.Base("longtian");
            Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
            while (wing.Airframes.Count < 120)
                wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = "usaf_b-52g", Status = AirframeStatus.Ready });
            Assert.True(sim.Strikes.SamsOver(longtian) > 0, "(SAM sites over Longtian)");
            for (int i = 0; i < 4; i++)
            {
                Flight far = Bombers(sim, "longtian", 300, loadout: "LandAttack", count: 10);
                sim.Strikes.Release(far, longtian);
                Assert.True(far.Airframes.Count == 10 && sim.State.Salvos.Last().Count == 120, $"from 300 nm none lost ({far.Airframes.Count} of 10 left)");
                sim.State.Salvos.Clear();
                foreach (Airframe a in far.Airframes)
                    a.Status = AirframeStatus.Ready;
                sim.State.Flights.Remove(far);
            }
            Assert.True(!sim.State.Messages.Any(m => m.Text.Contains("before they launched")), "nothing told from 300 nm");
            int lost = 0;
            for (int i = 0; i < 6 && lost == 0; i++)
            {
                Flight near = Bombers(sim, "longtian", 15, loadout: "LandAttack", count: 10);
                sim.Strikes.Release(near, longtian);
                lost = 10 - near.Airframes.Count;
                if (lost > 0)
                    Assert.True(sim.State.Messages.Any(m => m.Text.Contains("aircraft shot down by its SAM sites before they launched"))
                                && (near.Airframes.Count == 0 ? sim.State.Salvos.Count == 0 : sim.State.Salvos.Last().Count == 12 * near.Airframes.Count),
                                $"told, the shot down's missiles gone with them ({sim.State.Salvos.LastOrDefault()?.Count} let go by {near.Airframes.Count})");
                sim.State.Salvos.Clear();
            }
            Assert.True(lost > 0, "15 nm off, inside the SA-2s' reach: shooters lost before they launched");
        }, u => u.Contains("b-52")
            ? new[] { new LoadoutSpec { Name = "LandAttack", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["tlam"] = 12 }, FuelKg = 20000 } }
            : new LoadoutSpec[0]);
    }
}
