using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (0.22 R4b) The red AI when it is losing (the losing experiment): its lost ports
// retaken at once, weighted by worth, the bases its landings took counted among them; landings weighed by their sailing
// time, capped, and called back for a port lost; the target's own defences known; flights out of a battle diverting instead of
// running dry, and cover only where the enemy's aircraft are a threat; forces shifted to the front in need; strikes on fields only
// where it knows aircraft; air missions refused at their field not asked again at once; landing ships for a front without a yard and
// warships weighed more while it is losing; and the R4 leftovers (the fields' rest recorded as a battle is applied, the
// gauntlet's way: RoundFourTests).
internal static class RoundFourBTests
{
    // The test campaign with the Ropucha's lift (2 battalions: three make the AI's six), the groups at sea taken off and the
    // north's Amphibious Group gone (the tests make their own landings).
    // ((Rework P6, A2) `gameMaster` false: the commander's own landings (Commander.Invade), which run only for a side the game master doesn't
    // run for since A2 (the tutorial's, a side before its takeover); the tests of that logic run there.)
    private static CampaignSim Sim(IUnitCatalog catalog = null, Action<CampaignDefinition> edit = null, bool gameMaster = true)
    {
        catalog ??= new FixedCatalog();
        CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Fixture);
        campaign.ground.lift["wp_bdk_ropucha"] = 2;
        campaign.ai.gameMaster = gameMaster;
        edit?.Invoke(campaign);
        var sim = new CampaignSim(StateFactory.Create(campaign, catalog), TestWorld.Nav, catalog);
        sim.State.TaskForces.RemoveAll(t => t.AtSea || t.Name == "Amphibious Group");
        return sim;
    }

    // A red group of `units` in `port` (their home), full.
    private static TaskForce Docked(CampaignSim sim, string port, string name, params string[] units)
    {
        BaseDefinition b = sim.State.Definition.Base(port);
        var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "red", Nation = b.nation, PortId = port, Position = sim.State.Position(b), InPortSince = sim.State.Now };
        foreach (string unit in units)
        {
            var ship = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = $"{name} {group.Ships.Count + 1}", HomeId = port };
            Logistics.Fill(ship, sim.Catalog.Ship(unit));
            group.Ships.Add(ship);
        }
        group.SpeedKnots = Logistics.SpeedOf(group, sim.Catalog);
        sim.State.TaskForces.Add(group);
        return group;
    }

    // A red group of `units` at sea at `at`, full, their home `home`.
    private static TaskForce Out(CampaignSim sim, string name, GeoPoint at, string home, params string[] units)
    {
        TaskForce group = Docked(sim, home, name, units);
        group.PortId = null;
        group.SailedFrom = home;
        group.SailedAt = sim.State.Now;
        group.Position = at;
        return group;
    }

    // A landing ready in `port`: three Ropuchas (6 battalions) and five Krivaks beside them (the red groups there before taken off).
    private static TaskForce Landing(CampaignSim sim, string port)
    {
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == port);
        Docked(sim, port, "Escort Group", Enumerable.Repeat("wp_skr_krivak1", 5).ToArray());
        return Docked(sim, port, "Landing Group", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
    }

    // Red plans once, now.
    private static SideAiState Plan(CampaignSim sim)
    {
        SideAiState ai = sim.AI.Memory("red");
        ai.NextPlan = sim.State.Now;
        TestWorld.Pass(sim);
        sim.Advance(sim.State.Now.AddMinutes(1));
        return ai;
    }

    private static string Tasks(SideAiState ai, CampaignSim sim) => string.Join(" | ", ai.Tasks.Select(t => t.Describe(sim.State)));

    // --- 1. Retakes at once ----------------------------------------------------------------------------------------------------

    // Fixed (the experiment: its retakes waited out the 12-day respite, against ARCHITECTURE's "at once"). Within the south's
    // respite, nothing lost, Cam Ranh's landing waits; Yulin lost, it sails for Yulin at once, the respite notwithstanding, and with
    // another landing of the south under way (off Subic Bay, at its approach).
    public static void ARetakeDoesntWaitOutTheRespite()
    {
        CampaignSim calm = Sim(gameMaster: false);
        Landing(calm, "cam_ranh");
        calm.State.LastCapturedOnFront["red:south"] = calm.State.Now;
        Assert.True(!Plan(calm).Tasks.OfType<InvasionTask>().Any(), $"the respite, nothing lost: no landing ({Tasks(calm.AI.Memory("red"), calm)})");

        CampaignSim sim = Sim(gameMaster: false);
        TaskForce landing = Landing(sim, "cam_ranh");
        sim.State.LastCapturedOnFront["red:south"] = sim.State.Now;
        GeoPoint subic = sim.State.Position(sim.State.Definition.Base("subic_bay"));
        TaskForce other = Out(sim, "Other Landing", GeoPoint.Offset(subic, 270, 40), "cam_ranh", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = other.Id, BaseId = "subic_bay", Since = sim.State.Now });
        sim.State.BaseOwner["yulin"] = "blue";
        Plan(sim);
        Assert.True(ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == landing.Id && t.BaseId == "yulin"), $"Yulin retaken at once ({Tasks(ai, sim)})");
    }

    // (The experiment, once retakes no longer waited on a landing under way: a second landing sailed for the base the first made
    // for.) Yulin lost and a landing at sea already making for it: Cam Ranh's waits (nothing else lost, within the respite).
    public static void NoSecondLandingForTheSameBase()
    {
        CampaignSim sim = Sim();
        TaskForce landing = Landing(sim, "cam_ranh");
        sim.State.LastCapturedOnFront["red:south"] = sim.State.Now;
        sim.State.BaseOwner["yulin"] = "blue";
        GeoPoint yulin = sim.State.Position(sim.State.Definition.Base("yulin"));
        TaskForce first = Out(sim, "First Landing", GeoPoint.Offset(yulin, 180, 120), "cam_ranh", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = first.Id, BaseId = "yulin", Since = sim.State.Now });
        Plan(sim);
        Assert.True(!ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == landing.Id), $"one landing for Yulin ({Tasks(ai, sim)})");
    }

    // A depot ×0.3, a yard ×0.5, by income otherwise. Zhanjiang (income 2) and Guangzhou-Huangpu (a depot), both lost: from
    // Yulin the landing goes for Huangpu, twice as far, whatever its luck.
    public static void ARetakeGoesForWhatIsWorthMost()
    {
        CampaignSim sim = Sim(gameMaster: false, edit: c =>
        {
            c.bases.First(b => b.id == "zhanjiang").income = 2;
            c.bases.First(b => b.id == "huangpu").depot = true;
        });
        TaskForce landing = Landing(sim, "yulin");
        sim.State.BaseOwner["zhanjiang"] = sim.State.BaseOwner["huangpu"] = "blue";
        SideAiState ai = Plan(sim);
        Assert.True(ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == landing.Id && t.BaseId == "huangpu"), $"the depot first ({Tasks(ai, sim)})");
    }

    // The experiment: Sasebo, taken by red's opening landings and retaken by the player, was no lost port of red's. Now a base its
    // landings took and lost again is: retaken first, within the respite its capture began.
    public static void ABaseItTookAndLostIsALostPort()
    {
        CampaignSim sim = Sim(gameMaster: false);
        TaskForce landing = Landing(sim, "shanghai");
        BaseDefinition sasebo = sim.State.Definition.Base("sasebo");
        sim.AI.Memory("red");
        sim.Invasions.Capture(sasebo, "red", new List<GroundUnit>());
        sim.Invasions.Capture(sasebo, "blue", new List<GroundUnit>());
        SideAiState ai = sim.AI.Memory("red");
        Assert.True(ai.Conquered.Contains("sasebo") && sim.State.LastCapturedOnFront.ContainsKey("red:north"), "(remembered; the north's respite running)");
        Plan(sim);
        Assert.True(ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == landing.Id && t.BaseId == "sasebo"), $"Sasebo retaken first ({Tasks(ai, sim)})");
    }

    // --- 3. Sailing time, its cap, the recall -----------------------------------------------------------------------------------

    // Every ship at `knots`.
    private sealed class Speeds : IUnitCatalog
    {
        private readonly FixedCatalog _fixed = new FixedCatalog();
        private readonly double _knots;
        public Speeds(double knots) => _knots = knots;
        public ShipSpec Ship(string unitIni) => _fixed.Ship(unitIni);
        public WeaponSpec Weapon(string ammo) => _fixed.Weapon(ammo);
        public AircraftSpec Aircraft(string unitIni) => _fixed.Aircraft(unitIni);
        public string DisplayName(string unitIni) => _fixed.DisplayName(unitIni);
        public double ShipSpeedKnots(string unitIni) => _knots;
        public bool IsSubmarine(string unitIni) => _fixed.IsSubmarine(unitIni);
        public string AmmoName(string ammo) => _fixed.AmmoName(ammo);
        public AmmoCategory AmmoCategory(string ammo) => _fixed.AmmoCategory(ammo);
    }

    // A far landing held a front for weeks (after R4b: 5 days for retakes only): a retake sails at most MaxSailDays (5) by its
    // sea route at its speed, a new conquest MaxConquestSailDays (9). From Petropavlovsk at 5 kn, Korsakov, lost, is 6 days off or
    // more: not retaken; a conquest within 9 days is gone for instead. At 2.5 kn every target is past its cap: none sails.
    public static void NoLandingSailsBeyondItsCap()
    {
        CampaignSim slow = Sim(new Speeds(5), gameMaster: false);
        TaskForce landing = Landing(slow, "petropavlovsk");
        slow.State.BaseOwner["korsakov"] = "blue";
        BaseDefinition from = slow.State.Definition.Base("petropavlovsk");
        double Days(BaseDefinition to) => NavGrid.LengthNm(slow.Nav.FindPath(slow.State.Position(from), slow.State.Position(to))) / 5 / 24;
        Assert.True(Days(slow.State.Definition.Base("korsakov")) > Commander.MaxSailDays, $"(Korsakov {Days(slow.State.Definition.Base("korsakov")):0.0} days off)");
        SideAiState ai = Plan(slow);
        InvasionTask sailing = ai.Tasks.OfType<InvasionTask>().FirstOrDefault(t => t.MoverId == landing.Id);
        Assert.True(sailing != null && sailing.BaseId != "korsakov", $"at 5 kn: no retake of Korsakov, a conquest instead ({Tasks(ai, slow)})");
        double days = Days(slow.State.Definition.Base(sailing.BaseId));
        Assert.True(days > Commander.MaxSailDays && days <= Commander.MaxConquestSailDays, $"({sailing.BaseId}, {days:0.0} days: beyond a retake's 5, within 9)");

        CampaignSim crawl = Sim(new Speeds(2.5), gameMaster: false);
        Landing(crawl, "petropavlovsk");
        crawl.State.BaseOwner["korsakov"] = "blue";
        Assert.True(!Plan(crawl).Tasks.OfType<InvasionTask>().Any(), $"at 2.5 kn: every target past its cap, none sails ({Tasks(crawl.AI.Memory("red"), crawl)})");
    }

    // A landing at sea for Guam, 100 nm out of Cam Ranh, when Yulin is lost: called back, told; it regroups at Cam Ranh and lands
    // again from there, on Yulin.
    public static void ALandingAtSeaIsCalledBackForAPortLost()
    {
        CampaignSim sim = Sim(gameMaster: false);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "cam_ranh");
        Docked(sim, "cam_ranh", "Escort Group", Enumerable.Repeat("wp_skr_krivak1", 5).ToArray());
        GeoPoint camRanh = sim.State.Position(sim.State.Definition.Base("cam_ranh"));
        TaskForce landing = Out(sim, "Landing Group", GeoPoint.Offset(camRanh, 90, 100), "cam_ranh", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        SideAiState ai = sim.AI.Memory("red");
        var guam = new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "guam", Since = sim.State.Now };
        ai.Tasks.Add(guam);
        Plan(sim);
        Assert.True(!guam.Homeward, "(nothing lost: on it goes)");
        sim.State.BaseOwner["yulin"] = "blue";
        Plan(sim);
        Assert.True(guam.Homeward && landing.DestinationPortId is string port && sim.State.OwnerOf(port) == "red" && !AiFronts.North(sim.State.Base(port))
                    && sim.State.Messages.Any(m => m.SideId == "red" && m.Text.Contains($"breaks off its landing on {sim.State.Definition.Base("guam").name}") && m.Text.Contains(sim.State.Definition.Base("yulin").name)),
            $"called back to a port of the south ({landing.DestinationPortId}), told");
        for (int step = 0; step < 24 * 6 && !ai.Tasks.OfType<InvasionTask>().Any(t => t.BaseId == "yulin"); step++)
        {
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == landing.Id && t.BaseId == "yulin"), $"then lands on Yulin ({Tasks(ai, sim)})");
    }

    // --- 4. The target's own defences --------------------------------------------------------------------------------------------

    // The defence it weighs at a target, in DefenceUnit (36): its land units (an anti-ship battery 6, a SAM site 4, a ground unit 1),
    // its ships in port (9 each) and aircraft on the ground (6 each), with the contacts near it. Without the fog, as they are; under it,
    // as last seen: never seen, the garrison such a base has; once a group of its passes within 200 nm, its land units; its ships
    // only once a flight of its passes within 50 nm.
    // ((Rework P1: no fog of war for the enemy AI) Under the fog too it weighs them as they are (Invasions.Known, Knowledge.Truth);
    // the rule of what it last saw holds blind, F7's override (CampaignState.EnemyBlind).)
    public static void ItKnowsTheTargetsOwnDefences()
    {
        void Garrisons(CampaignDefinition c)
        {
            c.ground.garrisons["US"] = new List<string> { "usa_spa_m110a1", "usa_spa_m109a2" };
            c.ground.airDefence["US"] = new List<string> { "usa_sam_site_nike_hercules" };
            c.ground.troops["US"] = new List<string> { "usa_mbt_m60", "usa_aaa_vulcan", "usa_apc_m113" };
        }
        double Expected(BaseSighting s, bool forces) => (s.Batteries * Commander.BatteryStrength + s.SamSites * Commander.SamStrength + s.GroundUnits * Commander.TroopStrength
                                                         + (forces ? s.ShipsInPort * Commander.InPortStrength + s.Aircraft * Commander.ParkedStrength : 0)) / Commander.DefenceUnit;
        CampaignSim open = Sim(edit: Garrisons);
        BaseDefinition sasebo = open.State.Definition.Base("sasebo");
        BaseSighting truth = open.Invasions.Survey(sasebo);
        double known = open.AI.Commander.KnownDefence(open.AI.View("red"), sasebo);
        Assert.True(truth.ShipsInPort > 0 && truth.Batteries + truth.SamSites + truth.GroundUnits > 0 && Math.Abs(known - Expected(truth, true)) < 1e-9,
            $"without the fog, as it is: {truth.Describe()} = {known:0.00}");

        CampaignSim knows = Sim(edit: c => { Garrisons(c); c.fogOfWar = true; });
        BaseDefinition target = knows.State.Definition.Base("sasebo");
        double truly = knows.AI.Commander.KnownDefence(knows.AI.View("red"), target);
        Assert.True(Math.Abs(truly - Expected(knows.Invasions.Survey(target), true)) < 1e-9 && knows.State.IntelOf("red").Bases.Count == 0,
            $"under the fog, never seen: as it is all the same ({truly:0.00})");

        CampaignSim fog = Sim(edit: c => { Garrisons(c); c.fogOfWar = true; });
        fog.State.EnemyBlind = true;
        sasebo = fog.State.Definition.Base("sasebo");
        var (air, troops) = fog.Invasions.GarrisonOf(sasebo);
        double unseen = fog.AI.Commander.KnownDefence(fog.AI.View("red"), sasebo);
        Assert.True(Math.Abs(unseen - (air * Commander.SamStrength + troops * Commander.TroopStrength) / Commander.DefenceUnit) < 1e-9, $"never seen: such a base's garrison ({unseen:0.00})");
        GeoPoint at = fog.State.Position(sasebo);
        Out(fog, "Krivak", GeoPoint.Offset(at, 270, 150), "shanghai", "wp_skr_krivak1");
        fog.Invasions.LookAtBases("red");
        BaseSighting land = fog.Invasions.Known("red", sasebo);
        double seen = fog.AI.Commander.KnownDefence(fog.AI.View("red"), sasebo);
        Assert.True(land != null && land.ForcesAt == null && Math.Abs(seen - Expected(land, false)) < 1e-9, $"its land units as seen, its ships not yet ({seen:0.00})");
        fog.State.Flights.Add(new Flight { Id = fog.State.NextId(), Name = "Bear 1", SideId = "red", UnitIni = "wp_tu-95rt", Position = GeoPoint.Offset(at, 270, 30), FuelNm = 1000, MaxFuelNm = 1000 });
        fog.Invasions.LookAtBases("red");
        land = fog.Invasions.Known("red", sasebo);
        double recce = fog.AI.Commander.KnownDefence(fog.AI.View("red"), sasebo);
        Assert.True(land.ForcesAt != null && land.ShipsInPort > 0 && Math.Abs(recce - Expected(land, true)) < 1e-9 && recce > seen, $"and its ships once a flight saw them ({recce:0.00})");
    }

    // --- 5. Fuel after a battle, cover ------------------------------------------------------------------------------------------

    // Four P-3Cs 100 nm east of Misawa, 370 nm from their Atsugi, in a battle that burns them down to 50 nm of fuel. Short of the
    // way home and the reserve (120 nm), they left the battle at bingo: with 600 nm when they went in, for Atsugi, the way and the
    // reserve left; with 300, for Misawa, the nearest field they could reach; with 200, Misawa still, on the way alone (its reserve
    // short); with 90, none: home to the nearest field all the same, never lost. (Before, floored at the reserve, they
    // flew on and ran dry; then lost.)
    public static void AFlightShortOfFuelAfterABattleDivertsOrIsLost()
    {
        (CampaignSim, Flight, GeoPoint) After(double before)
        {
            CampaignSim sim = TestWorld.NewSim();
            sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
            sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "VP-40"), "usn_p-3c", "AirToAir", 4, "Orion 1", launchWhenReady: true, out _));
            sim.Advance(sim.State.Now.AddMinutes(40));
            Flight flight = sim.State.Flights.Single(f => f.Name == "Orion 1");
            GeoPoint at = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("misawa")), 90, 100);
            flight.Position = at;
            flight.Route.Clear();
            flight.FuelNm = before;
            var engagement = new Engagement { Id = sim.State.NextId(), Point = at, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
            var deployment = new Deployment();
            deployment.Flights.Add(flight);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            double burn = sim.Catalog.Aircraft(flight.UnitIni).LoiterBurnNmPerHour;
            sim.Battles.Apply(plan, new HashSet<string>(), (before - 50) / burn, autoResolved: true);
            return (sim, flight, at);
        }
        var (home, homeFlight, at1) = After(600);
        double atsugi = GeoPoint.DistanceNm(at1, home.State.Position(home.State.Definition.Base("atsugi")));
        Assert.True(home.State.Flights.Contains(homeFlight) && homeFlight.Returning && homeFlight.LandingBaseId == "atsugi" && Math.Abs(homeFlight.FuelNm - (atsugi + AirOperations.ReserveNm(homeFlight))) < 1,
            $"600 nm when it went in: home to Atsugi with the way and its reserve ({homeFlight.FuelNm:0} nm; {homeFlight.LandingBaseId})");
        var (divert, divertFlight, at2) = After(300);
        double misawa = GeoPoint.DistanceNm(at2, divert.State.Position(divert.State.Definition.Base("misawa")));
        Assert.True(divert.State.Flights.Contains(divertFlight) && divertFlight.Returning && divertFlight.LandingBaseId == "misawa"
                    && Math.Abs(divertFlight.FuelNm - (misawa + AirOperations.ReserveNm(divertFlight))) < 1 && divertFlight.ReturnReason.Contains("diverted"),
            $"300 nm: diverted to Misawa ({divertFlight.FuelNm:0} nm; {divertFlight.LandingBaseId}; {divertFlight.ReturnReason})");
        var (dry, dryFlight, _) = After(200);
        Assert.True(dry.State.Flights.Contains(dryFlight) && dryFlight.LandingBaseId == "misawa" && Math.Abs(dryFlight.FuelNm - 200) < 1,
            $"200 nm: Misawa within it, not with its reserve: there all the same, on what it has ({dryFlight.LandingBaseId}, {dryFlight.FuelNm:0} nm)");
        // ((Aircraft no longer run out of fuel on the campaign map; they always reach a base when they return) Not lost:
        // home to the nearest field on what it has.)
        var (lost, lostFlight, _) = After(90);
        Assert.True(lost.State.Flights.Contains(lostFlight) && lostFlight.Returning && lost.State.Squadrons.First(s => s.Name == "VP-40").Airframes.Count == 6
                    && !lost.State.Messages.Any(m => m.Text.Contains("ran out of fuel")), $"90 nm: no field in reach, home all the same ({lostFlight.LandingBaseId})");
    }

    // The experiment: 86 of red's fighters lost dry in 75 days had covered a group, relaunched each time the last pair landed, over
    // groups chasing submarines. Now a group sailing into a fight is covered only where the enemy's aircraft are a threat it knows
    // of (here: the 18th TFW's F-15s at Clark, 350 nm off), never a chase after a submarine, and once in 6 hours.
    public static void CoverOnlyAgainstAKnownAirThreatAndNotTooOften()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        SideAiState ai = sim.AI.Memory("red");
        var at = new GeoPoint(15.5, 114.5);
        TaskForce enemy = Out(sim, "Target", GeoPoint.Offset(at, 90, 200), "cam_ranh", "wp_skr_krivak1");
        enemy.SideId = "blue";
        enemy.Nation = "US";
        TaskForce boat = Out(sim, "Boat", GeoPoint.Offset(at, 0, 150), "cam_ranh", "wp_ss_kilo");
        boat.SideId = "blue";
        boat.Nation = "US";
        TaskForce group = Out(sim, "Chasers", at, "cam_ranh", "wp_skr_krivak1", "wp_skr_krivak1");
        TaskForce hunters = Out(sim, "Hunters", GeoPoint.Offset(at, 180, 20), "cam_ranh", "wp_skr_krivak1", "wp_skr_krivak1");
        void Tasked()
        {
            // (Its reorganising held off: its forward basing would fly Lingshui's Q-5s, the fighters in reach, away.)
            ai.Reorganised = sim.State.Now;
            if (ai.TaskOf(group.Id) is not InterceptTask)
                ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = group.Id, TargetId = enemy.Id, Why = "intercepting a threat to our bases", Since = sim.State.Now });
            if (ai.TaskOf(hunters.Id) is not InterceptTask)
                ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = hunters.Id, TargetId = boat.Id, Why = "hunting a submarine", Since = sim.State.Now });
        }
        bool Covered(TaskForce t) => ai.Tasks.OfType<AirMissionTask>().Any(m => m.Mission == AirMission.Cover && m.TargetId == t.Id);
        Tasked();
        Plan(sim);
        Assert.True(!Covered(group) && !Covered(hunters), "no enemy aircraft known within 400 nm: no cover");
        sim.State.Squadrons.First(s => s.Name == "18th TFW").BaseId = "clark";
        Tasked();
        Plan(sim);
        Assert.True(Covered(group) && !Covered(hunters) && ai.Covered.ContainsKey(group.Id), $"F-15s at Clark: the chase covered, not the submarine hunt ({Tasks(ai, sim)})");
        foreach (AirMissionTask cover in ai.Tasks.OfType<AirMissionTask>().Where(m => m.Mission == AirMission.Cover).ToList())
        {
            ai.Tasks.Remove(cover);
            foreach (PendingFlight arming in sim.State.PendingFlights.Where(p => p.SquadronId == cover.SquadronId).ToList())
                sim.Air.Cancel(arming);
        }
        sim.State.Now = sim.State.Now.AddHours(1);
        Tasked();
        Plan(sim);
        Assert.True(!Covered(group), "its cover over, not again within 6 h");
        sim.State.Now = sim.State.Now.AddHours(Commander.CoverRespiteHours);
        Tasked();
        Plan(sim);
        Assert.True(Covered(group), $"6 h on: again ({Tasks(ai, sim)})");
    }

    // --- Smaller: fronts, strikes, refused missions, production ------------------------------------------------------------------

    // Fixed (shift forces between fronts). Yulin lost and no landing of the south's: free groups of the north, which has more
    // warships, sail for the south's naval base nearest Yulin (Zhanjiang), two a round at most; the depots' guards stay. Nothing lost:
    // none.
    public static void FreeGroupsShiftToTheFrontThatLostAPort()
    {
        bool Shifted(CampaignSim s, SideAiState a, out string said)
        {
            List<ReturnTask> sent = a.Tasks.OfType<ReturnTask>().Where(r => r.PortId != null && s.State.Base(r.PortId) is BaseDefinition b && !AiFronts.North(b)
                                                                            && s.State.TaskForces.FirstOrDefault(t => t.Id == r.MoverId) is TaskForce g && AiFronts.North(s.State, g)).ToList();
            said = string.Join("; ", sent.Select(r => $"{s.State.TaskForces.First(t => t.Id == r.MoverId).Name} to {r.PortId}"));
            return sent.Count > 0;
        }
        CampaignSim calm = Sim();
        Assert.True(!Shifted(calm, Plan(calm), out string none), $"nothing lost: none shifted ({none})");

        CampaignSim sim = Sim();
        sim.State.BaseOwner["yulin"] = "blue";
        SideAiState ai = Plan(sim);
        Assert.True(Shifted(sim, ai, out string said) && ai.Tasks.OfType<ReturnTask>().Where(r => r.PortId == "zhanjiang").Count() <= Commander.BalanceGroups,
            $"north groups to Zhanjiang ({said})");
        Assert.True(sim.State.Definition.bases.Where(b => b.depot && AiFronts.North(b) && sim.State.OwnerOf(b.id) == "red")
                       .Where(b => sim.State.TaskForces.Any(t => t.SideId == "red" && t.PortId == b.id)).All(b => sim.State.TaskForces.Any(t => t.SideId == "red" && t.PortId == b.id && ai.TaskOf(t.Id) is not ReturnTask)),
            "every northern depot with groups keeps one");
    }

    // The experiment: of its strikes on fields, most found them empty. A landing at sea for Keelung, red's Badgers at Longtian with a
    // strike load: Ching Chuan Kang, near Keelung, empty, isn't struck; with the 18th TFW there, it is.
    public static void StrikesOnlyWhereItKnowsAircraft()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            AirMissionTask Strike(bool aircraft)
            {
                CampaignSim sim = TestWorld.NewSim(c =>
                {
                    c.ground.lift["wp_bdk_ivan_rogov"] = 2;
                    c.ground.lift["wp_bdk_ropucha"] = 2;
                });
                sim.State.TaskForces.RemoveAll(t => t.AtSea);
                SideAiState ai = sim.AI.Memory("red");
                Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
                badgers.BaseId = "longtian";
                sim.State.StockOf("longtian").Add("Bomb", 500);
                sim.State.StockOf("longtian").JetFuelT += 1000;
                if (aircraft)
                    sim.State.Squadrons.First(s => s.Name == "18th TFW").BaseId = "ching_chuan_kang";
                TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
                sim.Orders.Sortie(landing);
                ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "keelung", Since = sim.State.Now });
                ai.Tasks.RemoveAll(t => t is AirMissionTask a && a.SquadronId == badgers.Id);
                DailyStrikeTests.AnyTimeToday(sim);
                Plan(sim);
                return ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.StrikeBase);
            }
            Assert.True(Strike(aircraft: false) == null, "Ching Chuan Kang empty: no strike");
            Assert.True(Strike(aircraft: true)?.BaseId == "ching_chuan_kang", "aircraft known there: struck");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // The experiment: a field short of stocks refused the same mission round after round. Sokol's Su-15s, the only red squadron left,
    // with no aviation fuel: no patrol asked of them; fuelled, one; a patrol refused at their field (CampaignAI: remembered), none from
    // them for 6 hours, then again.
    public static void ARefusedAirMissionIsntAskedAgainAtOnce()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        Squadron sokol = sim.State.Squadrons.First(s => s.Name == "Interceptor Regiment");
        sim.State.Squadrons.RemoveAll(s => s.SideId == "red" && s != sokol);
        SideAiState ai = sim.AI.Memory("red");
        double fuel = sim.State.StockOf("sokol").JetFuelT;
        bool Patrols() => ai.Tasks.OfType<AirMissionTask>().Any(t => t.SquadronId == sokol.Id && t.Mission == AirMission.Cap);
        sim.State.StockOf("sokol").JetFuelT = 0;
        Plan(sim);
        Assert.True(!Patrols() && !ai.Tasks.OfType<AirMissionTask>().Any(t => t.SquadronId == sokol.Id), "no fuel at Sokol: nothing asked of it");

        var refused = new AirMissionTask { Id = sim.State.NextId(), Mission = AirMission.Cap, SquadronId = sokol.Id, UnitIni = "wp_su-15", LoadoutName = "AirToAir", Count = 2, Callsign = "Test 1", Since = sim.State.Now };
        ai.Tasks.Add(refused);
        sim.AI.Update();
        Assert.True(!ai.Tasks.Contains(refused) && ai.AirRefused.ContainsKey(Commander.RefusedKey(sokol.Id, AirMission.Cap)), "refused at its field: remembered");
        sim.State.StockOf("sokol").JetFuelT = fuel;
        sim.State.Now = sim.State.Now.AddHours(1);
        Plan(sim);
        Assert.True(!Patrols(), "fuelled, but refused within 6 h: not asked again");
        sim.State.Now = sim.State.Now.AddHours(Commander.AirRefusedHours);
        Plan(sim);
        Assert.True(Patrols(), $"6 h on: a patrol ({Tasks(ai, sim)})");
    }

    // Its memory of R4b is saved with the campaign.
    public static void TheLosingMemoryIsSaved()
    {
        CampaignSim sim = Sim();
        SideAiState ai = sim.AI.Memory("red");
        ai.Conquered.Add("sasebo");
        ai.Covered[42] = sim.State.Now;
        ai.AirRefused[Commander.RefusedKey(7, AirMission.Cap)] = sim.State.Now;
        ai.Recalled["chinhae"] = "korsakov";
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "R4b", CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId }), sim.State.Definition, out _, out string refused);
        SideAiState back = loaded?.AiSides["red"];
        Assert.True(refused == null && back.Conquered.Contains("sasebo") && back.Covered[42] == sim.State.Now && back.AirRefused.ContainsKey("7:Cap")
                    && back.Recalled.Count == 1 && back.Recalled["chinhae"] == "korsakov", $"saved ({refused})");
    }

    // --- R4b follow-ups ----------------------------------------------------------------------------------------------------------

    // Red plans every hour for `hours`, contacts passed.
    private static void Run(CampaignSim sim, double hours)
    {
        SideAiState ai = sim.AI.Memory("red");
        DateTime until = sim.State.Now.AddHours(hours);
        for (int step = 0; sim.State.Now < until; step++)
        {
            if (step % 6 == 0)
                ai.NextPlan = sim.State.Now;
            TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
    }

    // The case: at 10 kn, a northern landing 120 nm out of Qingdao for Chinhae, Korsakov lost: Korsakov is 4.9 days from
    // Qingdao by the straight line but 5.9 by sea, so called back to Qingdao it found Korsakov out of reach, sailed for Chinhae again
    // and was called back again, 29 times in 4 days. Now called back once, to a port from which Korsakov is within 5 days by sea
    // (Qingdao isn't one), and not sent for Chinhae again while Korsakov is lost.
    // ((P leftovers, rewritten) Its ships are Soviet classes and fly the Soviet flag, as before: docked at Qingdao they took
    // China's, and a Chinese landing is now held to China's home waters, Korsakov beyond them (AChineseLandingIsntCalledBackForAPortBeyondItsWaters).)
    public static void ARecallDoesntLoop()
    {
        CampaignSim sim = Sim(new Speeds(10));
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "qingdao");
        Docked(sim, "qingdao", "Escort Group", Enumerable.Repeat("wp_skr_krivak1", 5).ToArray()).Nation = "Soviet";
        GeoPoint qingdao = sim.State.Position(sim.State.Definition.Base("qingdao"));
        TaskForce landing = Out(sim, "Landing Group", GeoPoint.Offset(qingdao, 120, 120), "qingdao", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        landing.Nation = "Soviet";
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "chinhae", Since = sim.State.Now });
        sim.Orders.SetCourse(landing, sim.State.Position(sim.State.Definition.Base("chinhae")), append: false);
        sim.State.BaseOwner["korsakov"] = "blue";
        BaseDefinition korsakov = sim.State.Definition.Base("korsakov");
        double ByRoute(string from) => NavGrid.LengthNm(sim.Nav.FindPath(sim.State.Position(sim.State.Definition.Base(from)), sim.State.Position(korsakov))) / 10 / 24;
        Assert.True(GeoPoint.DistanceNm(qingdao, sim.State.Position(korsakov)) / 240 <= Commander.MaxSailDays && ByRoute("qingdao") > Commander.MaxSailDays,
            $"(Qingdao: within 5 days by the straight line, {ByRoute("qingdao"):0.0} by sea)");
        string port = null;
        for (int hour = 0; hour < 4 * 24 && port == null; hour++)
        {
            Run(sim, 1);
            if (ai.Tasks.OfType<InvasionTask>().FirstOrDefault(t => t.MoverId == landing.Id) is InvasionTask { Homeward: true })
                port = landing.DestinationPortId;
        }
        Assert.True(port != null && port != "qingdao" && ByRoute(port) <= Commander.MaxSailDays && ai.Recalled.TryGetValue("chinhae", out string why) && why == "korsakov",
            $"called back to {port} ({(port == null ? 0 : ByRoute(port)):0.0} days from Korsakov by sea), remembered");
        Run(sim, 4 * 24);
        int recalls = sim.State.Messages.Count(m => m.SideId == "red" && m.Text.Contains("breaks off its landing"));
        Assert.True(recalls <= 1 && !ai.Tasks.OfType<InvasionTask>().Any(t => t.BaseId == "chinhae" && !t.Homeward),
            $"once ({recalls}), and not for Chinhae again while Korsakov is lost ({Tasks(ai, sim)})");
    }

    // ((Rework P6, package B) The same scene with the landing a game master's keyed one (EnemyLandings): Korsakov lost and in reach,
    // it is never called back (Commander.Recall): it keeps its task for Chinhae, unsettled, for 2 days of red's plans.
    public static void AKeyedEnemyLandingIsNeverCalledBack()
    {
        CampaignSim sim = Sim(new Speeds(10));
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "qingdao");
        Docked(sim, "qingdao", "Escort Group", Enumerable.Repeat("wp_skr_krivak1", 5).ToArray()).Nation = "Soviet";
        GeoPoint qingdao = sim.State.Position(sim.State.Definition.Base("qingdao"));
        TaskForce landing = Out(sim, "Landing Group", GeoPoint.Offset(qingdao, 120, 120), "qingdao", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        landing.Nation = "Soviet";
        SideAiState ai = sim.AI.Memory("red");
        EnemyLanding record = EnemyLandings.Decide(sim.State, ai, sim.State.Definition.Base("chinhae"), warned: false);
        record.GroupId = landing.Id;
        var task = new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "chinhae", Since = sim.State.Now, EnemyLandingKey = record.Key };
        ai.Tasks.Add(task);
        sim.Orders.SetCourse(landing, sim.State.Position(sim.State.Definition.Base("chinhae")), append: false);
        sim.State.BaseOwner["korsakov"] = "blue";
        for (int hour = 0; hour < 2 * 24 && ai.TaskOf(landing.Id) == task && !task.Homeward; hour++)
            Run(sim, 1);
        int recalls = sim.State.Messages.Count(m => m.SideId == "red" && m.Text.Contains("breaks off its landing"));
        Assert.True(recalls == 0 && !ai.Recalled.ContainsKey("chinhae"), $"never called back ({recalls}; {Tasks(ai, sim)})");
        Assert.True(sim.State.TaskForces.Contains(landing) && (ai.TaskOf(landing.Id) == task && !task.Homeward || record.Outcome != null),
                    $"its task kept for Chinhae ({Tasks(ai, sim)}; {record.Outcome}: {record.Why})");
    }

    // ((P leftovers) The test above failed after the home-waters hold reached landings in port: the Chinese landing was called back to
    // Vladivostok for Korsakov, a port beyond China's home waters it may never land on, given a new target there at each plan and called back
    // again at once, 11 times in 4 days.) The same scene with a Chinese landing (red the game master's, taken over): Korsakov lost but beyond
    // China's waters, it is never called back (nor Chinhae remembered as forsaken for it); in 4 days no "breaks off". (Shown failing with Recall's
    // lost ports not held to its waters: 12 times.)
    public static void AChineseLandingIsntCalledBackForAPortBeyondItsWaters()
    {
        CampaignSim sim = Sim(new Speeds(10));
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.PortId == "qingdao");
        Docked(sim, "qingdao", "Escort Group", Enumerable.Repeat("wp_skr_krivak1", 5).ToArray());
        GeoPoint qingdao = sim.State.Position(sim.State.Definition.Base("qingdao"));
        TaskForce landing = Out(sim, "Landing Group", GeoPoint.Offset(qingdao, 120, 120), "qingdao", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "chinhae", Since = sim.State.Now });
        sim.Orders.SetCourse(landing, sim.State.Position(sim.State.Definition.Base("chinhae")), append: false);
        sim.State.BaseOwner["korsakov"] = "blue";
        sim.AI.Cast.Home.Refresh();
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength("red");
        Assert.True(sim.AI.Commander.HeldNavy(ai, landing) == "China" && !sim.AI.Commander.MayGo(ai, landing, sim.State.Position(sim.State.Definition.Base("korsakov")))
                    && sim.AI.Commander.MayGo(ai, landing, sim.State.Position(sim.State.Definition.Base("chinhae"))),
                    $"(a Chinese landing, held to China's waters: Chinhae within, Korsakov beyond; {sim.AI.Commander.HeldNavy(ai, landing)})");
        Run(sim, 4 * 24);
        int recalls = sim.State.Messages.Count(m => m.SideId == "red" && m.Text.Contains("breaks off its landing"));
        Assert.True(recalls == 0 && !ai.Recalled.ContainsKey("chinhae"), $"never called back for Korsakov ({recalls}; {Tasks(ai, sim)})");
    }

    // ((P leftovers) A recall regroups within its waters) A Chinese landing in the Sea of Japan just inside China's home waters, Korsakov
    // (beyond them) its nearest port, on its way to Otaru; Nakhodka (within them) lost: called back to retake Nakhodka, it regroups at a port
    // within China's waters, not at Korsakov. (Shown failing with Recall's regrouping ports not held: Korsakov.)
    public static void AChineseLandingCalledBackRegroupsWithinItsWaters()
    {
        CampaignSim sim = Sim(new Speeds(10));
        SideAiState ai = sim.AI.Memory("red");
        ai.TakenOver = true;
        ai.TakeoverAt = sim.State.Now;
        ai.TakeoverStrength = sim.AI.Cast.SideStrength("red");
        GeoPoint At(string id) => sim.State.Position(sim.State.Definition.Base(id));
        GeoPoint korsakov = At("korsakov");
        double bearing = GeoPoint.BearingDeg(korsakov, At("lushun"));
        bool Inside(GeoPoint p) => sim.AI.Cast.Home.Allows("red", "China", p);
        GeoPoint at = Enumerable.Range(1, 120).Select(i => GeoPoint.Offset(korsakov, bearing, i * 5.0))
            .Where(p => Inside(p) && sim.Orders.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)).Skip(4).First();
        TaskForce landing = Out(sim, "Landing Group", at, "qingdao", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        BaseDefinition nearest = sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "red")
            .OrderBy(b => GeoPoint.DistanceNm(at, sim.State.Position(b))).First();
        Assert.True(sim.AI.Commander.HeldNavy(ai, landing) == "China" && nearest.id == "korsakov" && !Inside(korsakov) && Inside(At("nakhodka")),
                    $"(a Chinese landing inside China's waters, {GeoPoint.DistanceNm(at, korsakov):0} nm from Korsakov, its nearest port ({nearest.id}), beyond them; Nakhodka within)");
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "otaru", Since = sim.State.Now });
        sim.Orders.SetCourse(landing, At("otaru"), append: false);
        sim.State.BaseOwner["nakhodka"] = "blue";
        sim.AI.Cast.Home.Refresh();
        string port = null;
        for (int hour = 0; hour < 6 && port == null; hour++)
        {
            Run(sim, 1);
            if (ai.Tasks.OfType<InvasionTask>().FirstOrDefault(t => t.MoverId == landing.Id) is InvasionTask { Homeward: true })
                port = landing.DestinationPortId;
        }
        Assert.True(port != null && port != "korsakov" && Inside(At(port)), $"called back, it regroups within China's waters ({port ?? "not called back"}; {Tasks(ai, sim)})");
    }

    // A landing in port that can retake the lost port sails for it first: the one at sea for Guam goes on.
    public static void ALandingInPortRetakesBeforeOneAtSeaIsCalledBack()
    {
        CampaignSim sim = Sim(gameMaster: false);
        TaskForce ready = Landing(sim, "cam_ranh");
        GeoPoint camRanh = sim.State.Position(sim.State.Definition.Base("cam_ranh"));
        TaskForce far = Out(sim, "Far Landing", GeoPoint.Offset(camRanh, 90, 100), "cam_ranh", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        SideAiState ai = sim.AI.Memory("red");
        var guam = new InvasionTask { Id = sim.State.NextId(), MoverId = far.Id, BaseId = "guam", Since = sim.State.Now };
        ai.Tasks.Add(guam);
        sim.State.BaseOwner["yulin"] = "blue";
        Plan(sim);
        Assert.True(ai.Tasks.OfType<InvasionTask>().Any(t => t.MoverId == ready.Id && t.BaseId == "yulin") && !guam.Homeward,
            $"Cam Ranh's landing for Yulin, the one at sea on for Guam ({Tasks(ai, sim)})");
    }

    // Under the fog, what it knows of a field's aircraft: a flight of ours near Ching Chuan Kang (its nearest field) counts there
    // while it never looked at it; a look since that saw it empty: none (no flight seen after it); a flight seen after that look:
    // counted again (the newer). And unknown is not empty: before a landing on Keelung it strikes Ching Chuan
    // Kang never looked at, never one it saw empty lately.
    // ((Rework P1) All of it blind, F7's override (CampaignState.EnemyBlind): knowing, it counts the aircraft really there, EnemyStrikesWhere
    // AircraftReallyAre.)
    public static void UnderTheFogAFieldsAircraftAreTheNewerOfALookAndFlightsSeen()
    {
        FixedCatalog.ExtraLoadouts = FixedCatalog.HeavyStrike;
        try
        {
            CampaignSim World()
            {
                CampaignSim w = TestWorld.NewSim(c =>
                {
                    c.fogOfWar = true;
                    c.ground.lift["wp_bdk_ivan_rogov"] = 2;
                    c.ground.lift["wp_bdk_ropucha"] = 2;
                    // ((Rework P6, A2) The strikes before a landing are the commander's own landings', a side the game master doesn't run for.)
                    c.ai.gameMaster = false;
                });
                w.State.EnemyBlind = true;
                w.State.TaskForces.RemoveAll(t => t.AtSea);
                return w;
            }
            CampaignSim sim = World();
            BaseDefinition cck = sim.State.Definition.Base("ching_chuan_kang");
            SideIntel intel = sim.State.IntelOf("red");
            intel.Contacts[99001] = new Contact { MoverId = 99001, Kind = ContactKind.Air, Position = GeoPoint.Offset(sim.State.Position(cck), 0, 20), LastSeen = sim.State.Now, Count = 2 };
            Assert.True(sim.AI.Commander.KnownAircraft(sim.AI.View("red"), cck) == 2, "never looked at: the flight seen near it");
            sim.State.Now = sim.State.Now.AddMinutes(30);
            intel.Bases[sim.Invasions.PlaceKey(cck)] = new BaseSighting { Holder = "blue", At = sim.State.Now, ForcesAt = sim.State.Now, Aircraft = 0 };
            Assert.True(sim.AI.Commander.KnownAircraft(sim.AI.View("red"), cck) == 0, "a look since saw it empty: none");
            sim.State.Now = sim.State.Now.AddMinutes(30);
            intel.Contacts[99002] = new Contact { MoverId = 99002, Kind = ContactKind.Air, Position = GeoPoint.Offset(sim.State.Position(cck), 90, 15), LastSeen = sim.State.Now, Count = 4 };
            Assert.True(sim.AI.Commander.KnownAircraft(sim.AI.View("red"), cck) == 4, "a flight seen after the look: counted");

            AirMissionTask Strike(bool lookedEmpty)
            {
                CampaignSim s = World();
                SideAiState ai = s.AI.Memory("red");
                Squadron badgers = s.State.Squadrons.First(q => q.Name == "Cam Ranh Air Group");
                badgers.BaseId = "longtian";
                s.State.StockOf("longtian").Add("Bomb", 500);
                s.State.StockOf("longtian").JetFuelT += 1000;
                ai.LastBaseStrike = s.State.Now;
                DailyStrikeTests.AnyTimeToday(s);
                if (lookedEmpty)
                    s.State.IntelOf("red").Bases[s.Invasions.PlaceKey(s.State.Definition.Base("ching_chuan_kang"))] =
                        new BaseSighting { Holder = "blue", At = s.State.Now, ForcesAt = s.State.Now, Aircraft = 0 };
                TaskForce landing = s.State.TaskForces.First(t => t.Name == "Amphibious Group");
                s.Orders.Sortie(landing);
                ai.Tasks.Add(new InvasionTask { Id = s.State.NextId(), MoverId = landing.Id, BaseId = "keelung", Since = s.State.Now });
                Plan(s);
                return ai.Tasks.OfType<AirMissionTask>().FirstOrDefault(t => t.Mission == AirMission.StrikeBase && t.BaseId == "ching_chuan_kang");
            }
            Assert.True(Strike(lookedEmpty: false) != null, "never looked at: struck before the landing (unknown is not empty)");
            Assert.True(Strike(lookedEmpty: true) == null, "seen empty lately: not struck");
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    // Under the fog a landing's group is covered where a field of ours near it hasn't been looked at (Clark, 350 nm
    // off, empty but unknown), and its next pair goes up as soon as the last has gone, the 6 h notwithstanding; a chase there isn't.
    // ((Rework P1) Blind, F7's override (CampaignState.EnemyBlind). Knowing, Clark is known empty: no field unknown, the landing not covered.)
    public static void ALandingIsCoveredAgainstAnUnknownField()
    {
        foreach (bool blind in new[] { false, true })
        {
            CampaignSim world = TestWorld.NewSim(c =>
            {
                c.fogOfWar = true;
                c.ground.lift["wp_bdk_ropucha"] = 2;
            });
            world.State.EnemyBlind = blind;
            world.State.TaskForces.RemoveAll(t => t.AtSea);
            SideAiState red = world.AI.Memory("red");
            red.Reorganised = world.State.Now;
            var off = new GeoPoint(15.5, 114.5);
            TaskForce group = Out(world, "Landing", off, "cam_ranh", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
            red.Tasks.Add(new InvasionTask { Id = world.State.NextId(), MoverId = group.Id, BaseId = "subic_bay", Since = world.State.Now, NotBefore = DateTime.MaxValue });
            Plan(world);
            bool covered = red.Tasks.OfType<AirMissionTask>().Any(m => m.Mission == AirMission.Cover && m.TargetId == group.Id);
            Assert.True(covered == blind, $"{(blind ? "blind: covered, Clark unknown" : "knowing: Clark empty, not covered")} ({Tasks(red, world)})");
        }

        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = true;
            c.ground.lift["wp_bdk_ropucha"] = 2;
        });
        sim.State.EnemyBlind = true;
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        SideAiState ai = sim.AI.Memory("red");
        ai.Reorganised = sim.State.Now;
        var at = new GeoPoint(15.5, 114.5);
        TaskForce landing = Out(sim, "Landing", at, "cam_ranh", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_skr_krivak1");
        TaskForce chasers = Out(sim, "Chasers", GeoPoint.Offset(at, 180, 30), "cam_ranh", "wp_skr_krivak1");
        ai.Tasks.Add(new InvasionTask { Id = sim.State.NextId(), MoverId = landing.Id, BaseId = "subic_bay", Since = sim.State.Now, NotBefore = DateTime.MaxValue });
        ai.Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = chasers.Id, TargetId = 0, Why = "intercepting a threat to our bases", Since = sim.State.Now });
        bool Covered(TaskForce t) => ai.Tasks.OfType<AirMissionTask>().Any(m => m.Mission == AirMission.Cover && m.TargetId == t.Id);
        Plan(sim);
        Assert.True(Covered(landing) && !Covered(chasers), $"the landing covered, Clark unknown; not the chase ({Tasks(ai, sim)})");
        foreach (AirMissionTask cover in ai.Tasks.OfType<AirMissionTask>().Where(m => m.Mission == AirMission.Cover).ToList())
        {
            ai.Tasks.Remove(cover);
            foreach (PendingFlight arming in sim.State.PendingFlights.Where(p => p.SquadronId == cover.SquadronId).ToList())
                sim.Air.Cancel(arming);
        }
        sim.State.Now = sim.State.Now.AddHours(1);
        ai.Reorganised = sim.State.Now;
        Plan(sim);
        Assert.True(Covered(landing), "its pair gone: the next one at once");
    }

    // An escort's call counts only the groups on their way from within its reach: a group of six called in from
    // 1,500 nm off (as BalanceFronts sends) no longer keeps the nearer one at Zhanjiang from being called.
    public static void AnEscortCallCountsOnlyGroupsWithinReach()
    {
        CampaignSim sim = Sim(gameMaster: false);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && (t.PortId == "cam_ranh" || t.PortId == "zhanjiang"));
        Docked(sim, "cam_ranh", "Landing Group", "wp_bdk_ropucha", "wp_bdk_ropucha", "wp_bdk_ropucha");
        TaskForce near = Docked(sim, "zhanjiang", "Near Group", Enumerable.Repeat("wp_skr_krivak1", 5).ToArray());
        GeoPoint camRanh = sim.State.Position(sim.State.Definition.Base("cam_ranh"));
        TaskForce far = Out(sim, "Far Group", GeoPoint.Offset(camRanh, 60, 1500), "shanghai", Enumerable.Repeat("wp_skr_krivak1", 6).ToArray());
        SideAiState ai = sim.AI.Memory("red");
        ai.Tasks.Add(new ReturnTask { Id = sim.State.NextId(), MoverId = far.Id, PortId = "cam_ranh", Since = sim.State.Now });
        sim.State.BaseOwner["yulin"] = "blue";
        Plan(sim);
        Assert.True(ai.TaskOf(near.Id) is ReturnTask { PortId: "cam_ranh" }, $"the near group called in all the same ({Tasks(ai, sim)})");
    }

    // BalanceFronts: not from a front in need itself (Nakhodka lost in the north too: none shifted south), and only
    // while the front in need has fewer warships (the south with forty more Krivaks at Zhanjiang: none).
    public static void FrontsBalanceOnlyFromAFrontNotInNeedAndWithMore()
    {
        bool Shifted(CampaignSim s, SideAiState a) => a.Tasks.OfType<ReturnTask>().Any(r => r.PortId != null && s.State.Base(r.PortId) is BaseDefinition b && !AiFronts.North(b)
                                                                                       && s.State.TaskForces.FirstOrDefault(t => t.Id == r.MoverId) is TaskForce g && AiFronts.North(s.State, g));
        CampaignSim both = Sim();
        both.State.BaseOwner["yulin"] = both.State.BaseOwner["nakhodka"] = "blue";
        Assert.True(!Shifted(both, Plan(both)), "both fronts in need: none");
        CampaignSim strong = Sim();
        strong.State.BaseOwner["yulin"] = "blue";
        for (int i = 0; i < 8; i++)
            Docked(strong, "zhanjiang", $"Krivak Group {i}", Enumerable.Repeat("wp_skr_krivak1", 5).ToArray());
        Assert.True(!Shifted(strong, Plan(strong)), "the south stronger: none");
    }

    // A base taken: every base of its place goes into the taker's memory, made if it had none yet.
    public static void AConquestRemembersItsWholePlace()
    {
        CampaignSim sim = Sim(edit: c => c.bases.First(b => b.id == "ching_chuan_kang").port = "tsoying");
        sim.State.AiSides.Remove("red");
        BaseDefinition tsoying = sim.State.Definition.Base("tsoying");
        List<string> place = sim.Invasions.CapturePlace(tsoying).Select(b => b.id).ToList();
        sim.Invasions.Capture(tsoying, "red", new List<GroundUnit>());
        Assert.True(place.Count > 1 && sim.State.AiSides.TryGetValue("red", out SideAiState ai) && place.All(ai.Conquered.Contains), $"its place remembered ({string.Join(", ", place)})");
    }

    // Its fuel read from a played battle is what it has: four P-3Cs 100 nm east of Misawa read at 300 nm, which
    // came in with 600: short of Atsugi (370 nm and the reserve), they divert to Misawa with the 300 they have (the bingo model would
    // have sent them home to Atsugi).
    public static void AFuelReadingIsWhatAFlightHas()
    {
        CampaignSim sim = TestWorld.NewSim();
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        sim.Air.Launch(sim.Air.Prepare(sim.State.Squadrons.First(s => s.Name == "VP-40"), "usn_p-3c", "AirToAir", 4, "Orion 1", launchWhenReady: true, out _));
        sim.Advance(sim.State.Now.AddMinutes(40));
        Flight flight = sim.State.Flights.Single(f => f.Name == "Orion 1");
        GeoPoint at = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("misawa")), 90, 100);
        flight.Position = at;
        flight.Route.Clear();
        flight.FuelNm = 600;
        var engagement = new Engagement { Id = sim.State.NextId(), Point = at, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        var deployment = new Deployment();
        deployment.Flights.Add(flight);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        var read = plan.Units.Where(u => u.Flight == flight).ToDictionary(u => u.Tag, u => new FlightExit { FuelShare = 300 / flight.MaxFuelNm });
        sim.Battles.Apply(plan, new HashSet<string>(), 0.5, flights: read);
        Assert.True(sim.State.Flights.Contains(flight) && flight.LandingBaseId == "misawa" && Math.Abs(flight.FuelNm - 300) < 1, $"to Misawa with what it has ({flight.LandingBaseId}, {flight.FuelNm:0} nm)");
    }
}
