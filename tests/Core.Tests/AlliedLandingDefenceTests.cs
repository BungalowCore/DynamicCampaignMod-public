using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (1.0.5, package B, rule sheet item 2: everything turns on it: a landing force is the first target of every allied
// base and carrier in reach, with no day's wait between strikes on it, and the nearest groups converge to get warships inside 20 nm of the base;
// one line, "<sector>: all forces to the defence of <base>.") AI/AlliedLandingDefence, each test with the rule switched off beside it
// (Commander.LandingDefence) where the old rule answers differently. (B2's follow-up: a strong group added too; the
// line is now "<sector> (<who>): reinforcing <base> against the landing.", "reinforcing <base>." while his side holds no contact on it.)
internal static class AlliedLandingDefenceTests
{
    private static CampaignDefinition _pacific;

    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The B-52s' anti-ship loadout (BaseCommandTests'): 2 "asm" each.
    private static LoadoutSpec[] AntiShip(string unitIni) => unitIni.Contains("b-52")
        ? new[] { new LoadoutSpec { Name = "AntiShip", ReadyUpMinutes = 30, CoolDownMinutes = 180, RangeFactor = 1, Weapons = { ["asm"] = 2 }, FuelKg = 20000 } }
        : new LoadoutSpec[0];

    // The tests' world, red's landing ships lifting 2 battalions each (red's Amphibious Group: 6, the AI's need), red asleep and nothing of red's
    // at sea; `sectors`: Pacific 1985's fleets and sectors on it; `fog`: the campaign's fog on; the game's odds (what joins counted). The B-52s
    // armed for ships wherever they are; `far`: their range 6,000 nm (2,000 nm out), the test catalogue's 1,200 otherwise.
    private static CampaignSim World(bool sectors = false, bool fog = false, bool far = false)
    {
        var catalog = new FixedCatalog();
        if (far)
            catalog.EditAircraft = s =>
            {
                if (s.IniName.Contains("b-52"))
                    s.CruiseRangeNm = 6000;
            };
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.ground.lift["wp_bdk_ivan_rogov"] = 2;
            c.ground.lift["wp_bdk_ropucha"] = 2;
            c.fogOfWar = fog;
            if (sectors)
            {
                c.fleets = Pacific.fleets;
                c.sectors = Pacific.sectors;
            }
        }, catalog, evenOdds: true);
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        if (sectors)
            sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    private static void Run(Action test)
    {
        FixedCatalog.ExtraLoadouts = AntiShip;
        Commander.LandingDefence = true;
        try
        {
            test();
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
            Commander.LandingDefence = true;
            Commander.StrongGroupToo = true;
            Commander.OnlyInTime = true;
            Commander.OutmatchedNotFree = true;
            Commander.ComingStrikes = true;
        }
    }

    private static GeoPoint At(CampaignSim sim, string baseId) => sim.State.Position(sim.State.Definition.Base(baseId));

    private static CommandNode Base(CampaignSim sim, string baseId, Stance stance)
    {
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOfBase(baseId);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = stance;
        tree.Sync(sim.State);
        return node;
    }

    private static CommandNode Sector(CampaignSim sim, string sectorId, Stance stance = Stance.Hold)
    {
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.SectorNode(sectorId);
        node.Steering.Stance = stance;
        CommandTree.PlayerSteers(node, CommandRules.StanceKey);
        tree.Set(node, Automation.Automatic);
        tree.Sync(sim.State);
        return node;
    }

    private static void Put(CampaignSim sim, TaskForce t, GeoPoint at)
    {
        if (!t.AtSea)
            sim.Orders.Sortie(t);
        t.Position = at;
        t.Route.Clear();
        t.LeavingPortUntil = default;
    }

    // Red's Amphibious Group at sea at `at`, on its way to take `baseId` (an AI InvasionTask, as the game master's).
    private static TaskForce Landing(CampaignSim sim, string baseId, GeoPoint at)
    {
        TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        Assert.True(sim.Nav.IsOpenWater(at), $"(the landing's place at sea: {at.Lat:F2},{at.Lon:F2})");
        Put(sim, landing, at);
        BaseDefenceTests.Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = baseId });
        Assert.True(sim.Invasions.Battalions(landing) > 0 && sim.Invasions.Landings().Any(l => l.TaskForce == landing && l.Base.id == baseId), "(a landing with battalions aboard)");
        return landing;
    }

    private static List<AirMissionTask> Strikes(CampaignSim sim, int targetId) =>
        sim.State.Command.Memory?.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && t.TargetId == targetId).ToList() ?? new List<AirMissionTask>();

    private static string Tasks(CampaignSim sim) =>
        string.Join(", ", sim.State.Command.Memory?.Tasks.Select(t => t.Describe(sim.State)) ?? Enumerable.Empty<string>());

    // Its strike flown and its aircraft home and ready, `hours` on (no step taken: the landing where it was); the squadrons' rest (6 h) passed.
    private static void BackAndReady(CampaignSim sim, double hours)
    {
        foreach (PendingFlight p in sim.State.PendingFlights.ToList())
            sim.Air.Cancel(p);
        sim.State.Command.Memory.Tasks.RemoveAll(t => t is AirMissionTask);
        foreach (Airframe a in sim.State.Squadrons.Where(s => s.SideId == "blue").SelectMany(s => s.Airframes))
        {
            a.Status = AirframeStatus.Ready;
            a.Until = default;
        }
        sim.State.Now = sim.State.Now.AddHours(hours);
    }

    private static List<string> Lines(CampaignSim sim) =>
        sim.State.Messages.Where(m => m.SideId == "blue" && (m.Text.Contains("): reinforcing ") || m.Text.Contains("nothing able to defend"))).Select(m => m.Text).ToList();

    // --- Strikes ---------------------------------------------------------------------------------------------------------------

    // Andersen on Defend, red's landing 250 nm off Apra Harbor making for it: struck at once, and again 7 h later when its B-52s are ready
    // (no 24 h wait). The rule off: Defend strikes nothing. ((B4) Off with B4's rule 1 too: the landing's route runs to Guam, so it is a group
    // coming at Andersen, which Defend now strikes once a day: the old Defend is what this compares with.)
    public static void DefendStrikesALandingAndAgainWithinTheDay() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            Commander.ComingStrikes = rule;
            CampaignSim sim = World();
            TaskForce landing = Landing(sim, "guam", GeoPoint.Offset(At(sim, "guam"), 270, 250));
            Base(sim, "andersen", Stance.Defend);
            sim.AI.CommandNow();
            int first = Strikes(sim, landing.Id).Count;
            BackAndReady(sim, 7);
            sim.AI.CommandNow();
            int second = Strikes(sim, landing.Id).Count;
            Assert.True(rule ? first == 1 && second == 1 : first == 0 && second == 0,
                        $"rule {(rule ? "on" : "off")}: Defend {(rule ? "strikes it at once and again 7 h on" : "strikes nothing")} ({first}, {second}; {Tasks(sim)})");
            if (rule)
                Assert.True(Strikes(sim, landing.Id).All(t => sim.State.Squadron(t.SquadronId).BaseId == "andersen") && sim.State.Command.Memory.Struck.ContainsKey(landing.Id),
                            "Andersen's B-52s, remembered as struck");
        }
    });

    // Andersen on Hold, the landing 250 nm off Wake making for it, some 1,000 nm from Andersen and from any group of ours (Hold's 300 nm far
    // behind; the B-52s' range 6,000 nm here): struck, and again 7 h later. The rule off: none (not a threat by Hold's rule).
    public static void HoldStrikesALandingBeyondItsReachAndAgain() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = World(far: true);
            GeoPoint at = GeoPoint.Offset(At(sim, "wake"), GeoPoint.BearingDeg(At(sim, "wake"), At(sim, "guam")), 250);
            TaskForce landing = Landing(sim, "wake", at);
            Assert.True(GeoPoint.DistanceNm(at, At(sim, "andersen")) > Commander.ThreatNm * 2, $"(far from Andersen: {GeoPoint.DistanceNm(at, At(sim, "andersen")):0} nm)");
            Base(sim, "andersen", Stance.Hold);
            sim.AI.CommandNow();
            int first = Strikes(sim, landing.Id).Count;
            BackAndReady(sim, 7);
            sim.AI.CommandNow();
            int second = Strikes(sim, landing.Id).Count;
            Assert.True(rule ? first == 1 && second == 1 : first == 0 && second == 0, $"rule {(rule ? "on" : "off")} ({first}, {second}; {Tasks(sim)})");
        }
        // (The old rule's day on a landing that is a threat by Hold's rule: 250 nm off Apra Harbor, so within 300 nm of Andersen: once, then
        // nothing within 24 h; the rule on: again.)
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = World();
            TaskForce landing = Landing(sim, "guam", GeoPoint.Offset(At(sim, "guam"), 270, 250));
            Base(sim, "andersen", Stance.Hold);
            sim.AI.CommandNow();
            int first = Strikes(sim, landing.Id).Count;
            BackAndReady(sim, 7);
            sim.AI.CommandNow();
            Assert.True(first == 1 && Strikes(sim, landing.Id).Count == (rule ? 1 : 0), $"rule {(rule ? "on: again" : "off: one a day")} ({first}, {Strikes(sim, landing.Id).Count})");
        }
    });

    // On Attack, a red surface group nearer Andersen and threatening it (by today's weights the first) and the landing on Wake far off: the
    // landing struck first. The rule off: the nearer group.
    public static void ALandingIsStruckBeforeAnythingElse() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = World(far: true);
            TaskForce landing = Landing(sim, "wake", GeoPoint.Offset(At(sim, "wake"), GeoPoint.BearingDeg(At(sim, "wake"), At(sim, "guam")), 250));
            TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            Put(sim, frunze, GeoPoint.Offset(At(sim, "andersen"), 0, 200));
            Base(sim, "andersen", Stance.Attack);
            sim.AI.CommandNow();
            List<int> struck = sim.State.Command.Memory.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike).Select(t => t.TargetId).ToList();
            Assert.True(struck.SequenceEqual(new[] { rule ? landing.Id : frunze.Id }), $"rule {(rule ? "on: the landing" : "off: the nearer threat")} first ({Tasks(sim)})");
        }
    });

    // The F-4Es and F-4EJs armed for ships too (the B-52s' loadout), for the tests with two fields.
    private static LoadoutSpec[] AntiShipToo(string unitIni) => unitIni.Contains("b-52") || unitIni.Contains("f-4e") ? AntiShip("b-52") : new LoadoutSpec[0];

    private static void ArmForShips(CampaignSim sim, string baseId, string unitIni) =>
        Logistics.AddAircraftStores(sim.State.StockOf(baseId), sim.Catalog, sim.Catalog.Aircraft(unitIni), 12);

    // (A test with two sources.) Kadena's B-52s and Kitty Hawk at sea, both on Hold and on Automatic, a landing
    // 200 nm east of her making for White Beach, in reach of both: both strike it in the same round, each its own strike. The rule off (the old
    // one strike at a target at a time, side-wide; the landing a threat by Hold's rule to both): one. (Fighter squadrons that fly CAP strike
    // nothing while their CAP is up, Commander.Launch: hence the bombers and the deck.)
    public static void AFieldAndACarrierBothStrikeInOneRound() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = DeckWorld();
            sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "kadena";
            ArmForShips(sim, "kadena", "usaf_b-52g");
            TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
            Put(sim, group, new GeoPoint(27.5, 125.0));
            Hull hawk = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
            TaskForce landing = Landing(sim, "white_beach", GeoPoint.Offset(group.Position, 90, 200));
            CommandTree tree = sim.State.Command;
            tree.Set(tree.NodeOf(group.Id), Automation.Automatic);
            tree.NodeOf(group.Id).Steering.Stance = Stance.Hold;
            Base(sim, "kadena", Stance.Hold);
            sim.AI.CommandNow();
            List<string> from = Strikes(sim, landing.Id).Select(t => t.CarrierHullId == hawk.Id ? "Kitty Hawk" : sim.State.Squadron(t.SquadronId).BaseId).OrderBy(b => b, StringComparer.Ordinal).ToList();
            Assert.True(rule ? from.SequenceEqual(new[] { "Kitty Hawk", "kadena" }) : from.Count == 1, $"rule {(rule ? "on: the field and the deck" : "off: one")} ({string.Join(", ", from)}; {Tasks(sim)})");
        }
    });

    // The deck catalogue's world: red's landing ships lifting, red asleep, its aircraft far off in Kamchatka (no air threat near the deck), the
    // game's odds; `sectors`: Pacific 1985's.
    private static CampaignSim DeckWorld(bool sectors = false)
    {
        var catalog = new CarrierAirTests.DeckCatalog();
        CampaignDefinition c = CampaignDefinition.Load(TestPaths.Fixture);
        c.ground.lift["wp_bdk_ivan_rogov"] = 2;
        c.ground.lift["wp_bdk_ropucha"] = 2;
        if (sectors)
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
        }
        var sim = new CampaignSim(StateFactory.Create(c, catalog), TestWorld.Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.OldCommandOdds = false;
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = DateTime.MaxValue;
        foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "red"))
            squadron.BaseId = "yelizovo";
        if (sectors)
            sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    // Kitty Hawk at sea on Automatic, on Defend, a landing 200 nm off her making for White Beach: her A-7Es
    // strike it, and over 3 h of the real loop she never comes within 150 nm (CommandRules.CarrierStandOffNm) of it.
    public static void AKeptSafeCarrierStrikesFromOffAndDoesNotClose() => Run(() =>
    {
        CampaignSim sim = DeckWorld();
        TaskForce group = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
        Put(sim, group, new GeoPoint(27.5, 125.0));
        Hull hawk = group.Ships.First(s => s.UnitIni == "usn_cv_kitty_hawk");
        GeoPoint at = GeoPoint.Offset(group.Position, 90, 200);
        Assert.True(GeoPoint.DistanceNm(at, At(sim, "white_beach")) <= Commander.ThreatNm, $"(within 300 nm of White Beach: {GeoPoint.DistanceNm(at, At(sim, "white_beach")):0})");
        TaskForce landing = Landing(sim, "white_beach", at);
        CommandTree tree = sim.State.Command;
        CommandNode node = tree.NodeOf(group.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = Stance.Defend;
        tree.Sync(sim.State);
        sim.AI.CommandNow();
        Assert.True(Strikes(sim, landing.Id).Any(t => t.CarrierHullId == hawk.Id), $"her strike at the landing ({Tasks(sim)})");
        double closest = GeoPoint.DistanceNm(group.Position, landing.Position);
        for (int step = 0; step < 18; step++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
            if (sim.State.TaskForces.Contains(landing) && landing.Ships.Count > 0 && group.AtSea)
                closest = Math.Min(closest, GeoPoint.DistanceNm(group.Position, landing.Position));
        }
        Assert.True(closest >= CommandRules.CarrierStandOffNm, $"never within 150 nm ({closest:0} nm; {node.Doing})");
    });

    // (Not only at even odds together.) A strong landing (the Amphibious Group with the Frunze and
    // Minsk groups' ships) 200 nm off Maizuru making for it, the Sea of Japan's groups each far weaker: no guard given (weighed against the
    // landing, not the guard's point); a converge or a shadow at it instead. The rule off: the guard given (nothing near the guard's point).
    public static void NoWeakGuardAgainstAStrongLandingFarOut() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = World(sectors: true);
            CommandTree tree = sim.State.Command;
            GeoPoint at = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 200))
                .First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan"
                            && sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && sim.Missions.GuardPoint(b) != null).All(b => b.id == "maizuru" || GeoPoint.DistanceNm(p, At(sim, b.id)) > GeoPoint.DistanceNm(p, At(sim, "maizuru"))));
            TaskForce landing = Landing(sim, "maizuru", at);
            foreach (string name in new[] { "Frunze Group", "Minsk Group" })
            {
                TaskForce escort = sim.State.TaskForces.First(t => t.Name == name);
                landing.Ships.AddRange(escort.Ships);
                escort.Ships.Clear();
            }
            CommandNode region = Sector(sim, "sea_of_japan");
            List<TaskForce> run = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => sim.State.TaskForces.First(t => t.Id == n.MoverId)).ToList();
            Assert.True(run.Count > 0 && run.All(t => !CommandRules.Accepts(Stance.Hold, sim.AI.Commander.Strength(t), sim.AI.Commander.Strength(landing))), "(each far weaker)");
            sim.AI.CommandNow();
            bool guarded = tree.Nodes.Any(n => n.Work?.Kind == MissionKind.GuardBase && n.Work.BaseId == "maizuru");
            bool converge = Commander.ConvergeOn(tree.Memory, landing.Id, shadows: true) != null;
            string jobs = $"{string.Join(", ", tree.Children(region).Select(n => $"{n.Job}: {n.Doing}"))}; {Tasks(sim)}";
            Assert.True(rule ? !guarded && converge && !tree.Memory.Tasks.Any(t => t is InterceptTask { Shadow: false } i && i.TargetId == landing.Id) : guarded,
                        $"rule {(rule ? "on: no guard, a shadow (too strong together)" : "off: the guard given")} ({jobs})");
        }
    });

    // The typical landing (red's Amphibious Group from 280 nm off Maizuru, sailing in) for 36 h of the real
    // loop with two fields (Misawa: the B-52s; Chitose: its F-4EJs armed for ships too, flying its CAP as well) on Hold and Kitty Hawk at sea in
    // the Sea of Japan's command: every strike at the landing by source and hour (printed for the report), struck from more than one source,
    // Maizuru held. The rule off beside it.
    public static void EveryoneInReachStrikesInTheRealLoop() => Run(() =>
    {
        FixedCatalog.ExtraLoadouts = AntiShipToo;
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = DeckWorld(sectors: true);
            CommandTree tree = sim.State.Command;
            sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "misawa";
            ArmForShips(sim, "misawa", "usaf_b-52g");
            ArmForShips(sim, "chitose", "jasdf_f-4ej");
            GeoPoint at = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 280)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan");
            TaskForce landing = Landing(sim, "maizuru", at);
            TaskForce carrier = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk");
            GeoPoint deck = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(at, i * 15, 220)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan");
            Put(sim, carrier, deck);
            tree.AssignToSector(sim.State, carrier.Id, "sea_of_japan");
            tree.Set(tree.NodeOf(carrier.Id), Automation.Automatic);
            Sector(sim, "sea_of_japan");
            Base(sim, "misawa", Stance.Hold);
            Base(sim, "chitose", Stance.Hold);
            DateTime t0 = sim.State.Now;
            int from = sim.State.Messages.Count;
            var seen = new HashSet<int>();
            var flown = new List<string>();
            bool fell = false;
            for (int step = 0; step < 6 * 36; step++)
            {
                if (sim.State.PendingEngagement is Engagement e)
                {
                    if (e.Landing != null)
                        sim.Invasions.LeaveToGarrison(e);
                    else
                        sim.State.PendingEngagement = null;
                }
                sim.Advance(sim.State.Now.AddMinutes(10));
                foreach (AirMissionTask t in tree.Memory.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && t.TargetId == landing.Id && seen.Add(t.Id)))
                    flown.Add($"{(sim.State.Now - t0).TotalHours:0.0}h:{(t.CarrierHullId != 0 ? "KittyHawk" : sim.State.Squadron(t.SquadronId)?.BaseId)}:{t.Count}x{t.UnitIni}");
                fell |= sim.State.OwnerOf("maizuru") != "blue";
                if (!sim.State.TaskForces.Contains(landing) || landing.Ships.Count == 0)
                    break;
            }
            List<string> said = sim.State.Messages.Skip(from).Where(m => m.SideId == "blue").Select(m => m.Text)
                .Where(t => t.StartsWith("Sea of Japan") || t.Contains("air strike on") || t.StartsWith("Battle") || t.StartsWith("After the battle") || t.Contains("broke off")).ToList();
            string what = $"rule {(rule ? "on" : "off")}: {string.Join("; ", flown)} | landing ships left {(sim.State.TaskForces.Contains(landing) ? landing.Ships.Count : 0)} of 4, "
                          + $"{(sim.State.Now - t0).TotalHours:0} h, Maizuru {(fell ? "fell" : "held")} || {string.Join(" | ", said)}";
            int sources = flown.Select(f => f.Split(':')[1]).Distinct().Count();
            Assert.True(rule ? !fell && sources >= 2 : true, what);
        }
    });

    // ((Go in at once) A3's converge scene (AlliedConvergeTests.Make: A and B, single ships of two
    // sectors, at even odds only together) with red's group a landing (the Amphibious Group's three landing ships, 6 battalions, joined to it,
    // its warships cut again until A and B together take it on) making for Maizuru, held where it is; the converge forms and A holds on its
    // ring for B. Then the landing is put 15 nm off Maizuru, its defences down, its hold begun: at the next round both arms are released, and
    // stepping on, Maizuru is still ours 4.5 h later. The rule off: still holding at that round. `strong`: red's warships made whole again
    // before the hold, so A and B are below even together: nobody released.
    private static (AlliedConvergeTests.Scene S, TimedAttack A, InvasionTask Task) ConvergeOnALanding(double backNm = 200, GeoPoint? redAt = null)
    {
        AlliedConvergeTests.Scene s = AlliedConvergeTests.Make(redAt: redAt);
        CampaignSim sim = s.Sim;
        sim.State.Definition.ground.lift["wp_bdk_ivan_rogov"] = 2;
        sim.State.Definition.ground.lift["wp_bdk_ropucha"] = 2;
        TaskForce amph = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        List<Hull> lift = amph.Ships.Where(h => sim.Invasions.LiftOf(h) > 0).ToList();
        amph.Ships.RemoveAll(lift.Contains);
        s.Red.Ships.AddRange(lift);
        Commander c = sim.AI.Commander;
        // (Red's warships taken off but one; then A and B given warships of our groups elsewhere in turn, one at a time, until together, not
        // alone, they take the landing on.)
        while (s.Red.Ships.Count(h => sim.Invasions.LiftOf(h) == 0) > 1)
            s.Red.Ships.Remove(s.Red.Ships.Last(h => sim.Invasions.LiftOf(h) == 0));
        var spare = new Queue<(TaskForce From, Hull Ship)>(sim.State.TaskForces
            .Where(t => t.SideId == "blue" && t != s.A && t != s.B && !s.Guards.Contains(t) && t.Convoy == null && !t.Ships.Any(h => sim.Catalog.Ship(h.UnitIni).HasRole("Carrier")))
            .SelectMany(t => t.Ships.Where(h => !sim.Catalog.IsSubmarine(h.UnitIni) && sim.Invasions.LiftOf(h) == 0).Select(h => (t, h))).ToList());
        for (int i = 0; !CommandRules.Accepts(Stance.Hold, c.Strength(s.A) + c.Strength(s.B), c.Strength(s.Red)) && spare.Count > 0; i++)
        {
            var (from, ship) = spare.Dequeue();
            from.Ships.Remove(ship);
            (i % 2 == 0 ? s.A : s.B).Ships.Add(ship);
        }
        sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Ships.Count == 0 && t != s.A && t != s.B);
        s.Tree.Sync(sim.State);
        double both = c.Strength(s.A) + c.Strength(s.B);
        Assert.True(CommandRules.Accepts(Stance.Hold, both, c.Strength(s.Red)) && !CommandRules.Accepts(Stance.Hold, Math.Max(c.Strength(s.A), c.Strength(s.B)), c.Strength(s.Red))
                    && sim.Invasions.Battalions(s.Red) >= Invasions.AiBattalions, $"(A and B together, not alone, take the landing on: {c.Strength(s.A):0} + {c.Strength(s.B):0} against {c.Strength(s.Red):0})");
        var task = new InvasionTask { MoverId = s.Red.Id, BaseId = "maizuru", NotBefore = DateTime.MaxValue };
        BaseDefenceTests.Red(sim).Tasks.Add(task);
        Assert.True(GeoPoint.DistanceNm(s.Red.Position, At(sim, "maizuru")) <= Commander.ThreatNm, "(within 300 nm of Maizuru)");
        sim.AI.CommandNow();
        TimedAttack a = s.Ai.Rhythm.Attacks.FirstOrDefault(x => x.Sector != 0 && x.Over == default && !x.Shadowing);
        Assert.True(a != null && a.ArmIds.Count == 2, $"(a converge of two on the landing: {Tasks(sim)})");
        // (Until one arm holds on its ring waiting for the other: B set back `backNm` from red, so that A is there first.)
        GeoPoint back = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(s.Red.Position, GeoPoint.BearingDeg(s.Red.Position, s.B.Position) + i * 15, backNm))
            .FirstOrDefault(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.Nav.FindPath(p, s.Red.Position) != null);
        if (!back.Equals(default(GeoPoint)))
        {
            s.B.Position = back;
            s.B.Route.Clear();
        }
        for (int i = 0; i < 48 && !s.Tree.Nodes.Any(n => n.Doing?.StartsWith("holding off ") == true) && a.ReleasedAt == default; i++)
        {
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(a.ReleasedAt == default && s.Tree.Nodes.Any(n => n.Doing?.StartsWith("holding off ") == true),
                    $"(an arm holding for the other: {Tasks(sim)}; A {GeoPoint.DistanceNm(s.A.Position, s.Red.Position):0} nm {s.Tree.NodeOf(s.A.Id)?.Doing}; B {GeoPoint.DistanceNm(s.B.Position, s.Red.Position):0} nm {s.Tree.NodeOf(s.B.Id)?.Doing}; "
                    + $"over {a.Over} {a.Why}; ring {a.FirstOnRing}; {sim.State.Now})");
        return (s, a, task);
    }

    // The landing put 15 nm off Maizuru with its defences down and its capture clock begun.
    private static void HoldOff(CampaignSim sim, TaskForce landing, InvasionTask task)
    {
        GeoPoint off = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 15)).First(p => sim.Nav.IsOpenWater(p));
        landing.Position = off;
        landing.Route.Clear();
        TestWorld.DestroyDefences(sim, "maizuru");
        foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.PortId == "maizuru").ToList())
        {
            t.PortId = "kure";
            t.Position = At(sim, "kure");
        }
        task.NotBefore = default;
        task.HoldSince = sim.State.Now;
        sim.State.AssaultsMet.Add(Invasions.ApproachKey(landing.Id, "maizuru"));
        Assert.True(sim.Invasions.Holds().Any(h => h.TaskForce == landing), "(its hold begun)");
    }

    // What a converge on a holding landing did, stepped on from the hold's start for `hours` (the real loop): when each arm started its run in
    // (released) and was first in a battle, the battles the arms were in (hours from the start; the arms present), whether the clock was stopped
    // or the landing called off, Maizuru's owner, and a line of it all for the report.
    private sealed class GoInRun
    {
        public Dictionary<string, double> Started = new Dictionary<string, double>(), FirstBattle = new Dictionary<string, double>();
        public List<(double At, List<string> Arms)> Battles = new List<(double, List<string>)>();
        public bool Stopped, CalledOff;
        public string Owner, Said;
        // ((B2's leftover, "1. Only groups in time") After the hold's first round: each arm's (A, B, a third) task and Doing, and whether the
        // converge is over and why; at the end the same.
        public string AfterFirst, AtEnd;
        public bool OverAfterFirst;
        // ((B2's leftover, the repeated break-off) Every "broke off (" line A's commander said, and A's Doing each time it changed.)
        public List<string> BrokeOff = new List<string>(), ADoings = new List<string>(), ThirdJobs = new List<string>();
    }

    // A converge arm's task as described (InterceptTask.Describe with its Why).
    private const string Arm = ": converging on the enemy";

    private static string ArmsNow(CampaignSim sim, IEnumerable<TaskForce> groups, TimedAttack a) =>
        string.Join("; ", groups.Select(g => $"{g.Name}: {sim.State.Command.Memory.TaskOf(g.Id)?.Describe(sim.State) ?? "no task"} / \"{sim.State.Command.NodeOf(g.Id)?.Doing}\" "
                                             + $"{(g.AtSea ? $"{GeoPoint.DistanceNm(g.Position, At(sim, "maizuru")):0} nm off Maizuru" : $"in {g.PortId}")}"))
        + $" | converge {(a.Over == default ? "on" : $"over ({a.Why})")}";

    // `inTime`: AlliedConverge's "only groups in time" (Commander.OnlyInTime) on; `third`: a third arm put into the converge before the hold.
    private static GoInRun RunGoIn(bool rule, double backNm, double hours, bool inTime = true, Func<AlliedConvergeTests.Scene, TimedAttack, TaskForce> third = null, bool outmatched = true)
    {
        Commander.LandingDefence = rule;
        Commander.OnlyInTime = inTime;
        Commander.OutmatchedNotFree = outmatched;
        // (Red some 70 nm north of Maizuru while they form; B set back `backNm` from it, A some 220 nm: A on its ring first.)
        var (s, a, task) = ConvergeOnALanding(backNm: backNm, redAt: new GeoPoint(36.6, 135.4));
        CampaignSim sim = s.Sim;
        TaskForce c3 = third?.Invoke(s, a);
        HoldOff(sim, s.Red, task);
        var run = new GoInRun();
        DateTime start = sim.State.Now, until = start.AddHours(hours);
        int reports = sim.State.Reports.Count;
        var names = new[] { s.A.Name, s.B.Name }.Concat(c3 != null ? new[] { c3.Name } : new string[0]).ToArray();
        var groups = new[] { s.A, s.B }.Concat(c3 != null ? new[] { c3 } : new TaskForce[0]).ToList();
        bool first = true;
        while (sim.State.Now < until && sim.State.OwnerOf("maizuru") == "blue")
        {
            if (first)
            {
                // (Its first round at once, a minute on: the hold seen at the commanders' next plan.)
                sim.State.Now = sim.State.Now.AddMinutes(1);
                sim.AI.CommandNow();
                first = false;
                run.AfterFirst = ArmsNow(sim, groups, a);
                run.OverAfterFirst = a.Over != default;
            }
            else
            {
                if (sim.State.PendingEngagement is Engagement e)
                {
                    if (e.Landing != null)
                        sim.Invasions.LeaveToGarrison(e);
                    else
                        sim.State.PendingEngagement = null;
                }
                sim.Advance(sim.State.Now.AddMinutes(10));
            }
            double h = (sim.State.Now - start).TotalHours;
            CommandNode aNode = s.Tree.NodeOf(s.A.Id);
            string doing = aNode == null ? null : $"{aNode.Doing} [job {aNode.Job ?? "none"}]";
            if (doing != null && run.ADoings.LastOrDefault()?.EndsWith(doing) != true)
                run.ADoings.Add($"{h:0.0} h, {GeoPoint.DistanceNm(s.A.Position, s.Red.Position):0} nm from red: {doing}");
            if (c3 != null && s.Tree.NodeOf(c3.Id) is CommandNode n3 && run.ThirdJobs.LastOrDefault()?.EndsWith($" {n3.Job ?? "none"}") != true)
                run.ThirdJobs.Add($"{h:0.0} h {n3.Job ?? "none"}");
            foreach (InterceptTask t in s.Ai.Tasks.OfType<InterceptTask>().Where(t => t.AttackId == a.Id && t.Released != default))
                if (sim.State.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce g && !run.Started.ContainsKey(g.Name))
                    run.Started[g.Name] = (t.Released - start).TotalHours;
            foreach (BattleReport r in sim.State.Reports.Skip(reports).ToList())
            {
                reports++;
                List<string> present = names.Where(n => r.Player?.Present.Any(p => p.StartsWith(n + ":")) == true).ToList();
                if (present.Count == 0)
                    continue;
                run.Battles.Add((h, present));
                foreach (string n in present.Where(n => !run.FirstBattle.ContainsKey(n)))
                    run.FirstBattle[n] = h;
            }
        }
        run.Stopped = sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith("The enemy landing's hold off Maizuru is stopped"));
        run.CalledOff = sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains("the enemy landing on Maizuru is called off"));
        run.Owner = sim.State.OwnerOf("maizuru");
        run.AtEnd = ArmsNow(sim, groups, a);
        run.BrokeOff = sim.State.Messages.Where(m => m.SideId == "blue" && m.Text.StartsWith(s.A.Name + " (") && m.Text.Contains(": broke off (")).Select(m => m.Text).ToList();
        Commander.OnlyInTime = true;
        Commander.OutmatchedNotFree = true;
        run.Said = $"rule {(rule ? "on" : "off")}{(inTime ? "" : ", in time off")}, B {backNm:0} nm back: started {string.Join(", ", run.Started.Select(x => $"{x.Key} {x.Value:0.0} h"))}; "
                   + $"battles {string.Join(", ", run.Battles.Select(b => $"{b.At:0.0} h [{string.Join(" + ", b.Arms)}]"))}; clock stopped {run.Stopped}, called off {run.CalledOff}; "
                   + $"Maizuru {run.Owner} at {(sim.State.Now - start).TotalHours:0.0} h || "
                   + string.Join(" | ", sim.State.Messages.Where(m => m.SideId == "blue" && (m.Text.StartsWith("Battle") || m.Text.Contains("broke off") || m.Text.Contains("fallen") || m.Text.Contains("called off"))).Select(m => m.Text).TakeLast(6))
                   + $" || after the first round: {run.AfterFirst} || at the end: {run.AtEnd}";
        return run;
    }

    // ((At once, arriving together) The landing starts its hold while A holds on its ring for B: both run in
    // from where they are, timed so that both are in the one battle with it, no arm fights it alone; that battle no later than under the old
    // forming rule in the same scene; the landing beaten off (the clock stopped or the landing called off) and Maizuru held. The rule off: the
    // old behaviour, printed beside it.
    public static void ConvergingArmsGoInOnceTheLandingHolds() => Run(() =>
    {
        GoInRun now = RunGoIn(true, 240, Invasions.InvadeHours + 0.5), old = RunGoIn(false, 240, Invasions.InvadeHours + 0.5);
        Console.WriteLine("GOIN " + now.Said);
        Console.WriteLine("GOIN " + old.Said);
        Assert.True(now.Battles.Count > 0 && now.Battles[0].Arms.Count == 2, $"both arms in the first battle, none alone ({now.Said})");
        // (Against the old rule's first battle with both arms in it: in this scene it has none, its arms meeting the landing one by one.)
        double together = old.Battles.Where(b => b.Arms.Count == 2).Select(b => b.At).DefaultIfEmpty(double.MaxValue).First();
        Assert.True(now.Battles[0].At <= together + 1e-6, $"no later than the old rule's joint battle ({now.Said} / {old.Said})");
        Assert.True((now.Stopped || now.CalledOff) && now.Owner == "blue", $"beaten off, Maizuru held ({now.Said})");
    });

    // ((Only groups in time; before, a far arm was waited for, where A waited on its ring
    // for B and Maizuru fell without a fight) B set back 600 nm, a run of far more than the 4 h the base has left: at the hold's first round B is
    // let go ("B could not join in time") and A alone is below even, so the attack is called off at once: no arm holds off or converges, none
    // goes in alone, and neither is sent after the landing again (A: called off; B: let go). What each does and reads is printed. With "only in
    // time" off (B2 as committed): A is still an arm after the first round, stopped where it is waiting for B's run (printed beside it).
    public static void AFarArmIsLetGoWhenTheLandingHolds() => Run(() =>
    {
        GoInRun now = RunGoIn(true, 600, 12), old = RunGoIn(true, 600, 12, inTime: false);
        Console.WriteLine("GOINFAR " + now.Said);
        Console.WriteLine("GOINFAR " + old.Said);
        // (B's Doing still reads its converge until its own commander's next round, half an hour on: printed.)
        string aNow = now.AfterFirst.Split(';')[0];
        Assert.True(now.OverAfterFirst && !now.AfterFirst.Contains(Arm) && !aNow.Contains("\"holding off") && !aNow.Contains("\"converging"),
                    $"called off at the first round, nobody waiting or converging ({now.AfterFirst})");
        Assert.True(now.Battles.Count == 0 || now.Battles[0].Arms.Count == 2, $"no arm alone in its first battle ({now.Said})");
        Assert.True(!old.OverAfterFirst && old.AfterFirst.Split(';')[0].Contains(Arm), $"(the old rule: A still an arm, waiting for B where it is: {old.AfterFirst})");
    });

    // ((B2's leftover: package A's repeated break-off, seen in this scene's old printouts: four "broke off (outmatched ...)" lines in four
    // hours) After the call-off A is free; its sector gives it a station whose way passes red, it breaks off, covers, and is given another job
    // at once. A covering group its commander's own odds break-off would still fire on where it is (CommanderOdds.Outmatched) is no free group
    // (RegionCommand.Available): one "broke off" line in the 12 h; it covers until clear of red's join range, then takes work again. Off: six.
    public static void ABrokenOffGroupKeepsCoveringUntilClear() => Run(() =>
    {
        GoInRun now = RunGoIn(true, 600, 12), old = RunGoIn(true, 600, 12, outmatched: false);
        Console.WriteLine($"LOOP on: {now.BrokeOff.Count} || {string.Join(" | ", now.BrokeOff)} || {string.Join(" | ", now.ADoings)}");
        Console.WriteLine($"LOOP off: {old.BrokeOff.Count} || {string.Join(" | ", old.BrokeOff)} || {string.Join(" | ", old.ADoings)}");
        Assert.True(old.BrokeOff.Count >= 4, $"(the old rule: four or more: {old.BrokeOff.Count})");
        Assert.True(now.BrokeOff.Count == 1, $"one break-off line ({now.BrokeOff.Count}: {string.Join(" | ", now.BrokeOff)})");
        Assert.True(now.ADoings.Any(d => d.Contains("ordered by ")), $"not stuck: it takes work again ({string.Join(" | ", now.ADoings)})");
    });

    // (Three arms, two in time: the 240 nm scene (A and B in time, together at even odds) with a third arm, Escort-sized, put
    // into the converge 600 nm back before the hold: at its first round the third is let go and keeps its own work (no converge task, not drafted
    // again: GaveUpChase), A and B go on, timed together: both in the first battle, the third in none, Maizuru held. Off: the third still an arm
    // after the first round.)
    public static void TwoArmsInTimeGoTogetherTheThirdKeepsItsWork() => Run(() =>
    {
        TaskForce Third(AlliedConvergeTests.Scene s, TimedAttack a)
        {
            CampaignSim sim = s.Sim;
            CommandTree tree = s.Tree;
            TaskForce c = sim.State.TaskForces.Where(t => t.SideId == "blue" && t != s.A && t != s.B && !s.Guards.Contains(t) && t.Convoy == null && t.Ships.Count > 0
                                                         && !t.Ships.Any(h => sim.Catalog.Ship(h.UnitIni).HasRole("Carrier") || sim.Catalog.IsSubmarine(h.UnitIni) || sim.Invasions.LiftOf(h) > 0)
                                                         && tree.NodeOf(t.Id) != null)
                .OrderBy(t => t.Id).First();
            GeoPoint back = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(s.Red.Position, GeoPoint.BearingDeg(s.Red.Position, s.A.Position) + i * 15, 600))
                .First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.Nav.FindPath(p, s.Red.Position) != null);
            Put(sim, c, back);
            tree.AssignToSector(sim.State, c.Id, s.Region.SectorId);
            tree.Sync(sim.State);
            tree.NodeOf(c.Id).ReassignedAt = default;
            s.Ai.Tasks.RemoveAll(t => t.MoverId == c.Id);
            s.Ai.Tasks.Add(new InterceptTask { MoverId = c.Id, TargetId = s.Red.Id, Why = "converging on the enemy", AttackId = a.Id });
            a.ArmIds.Add(c.Id);
            return c;
        }
        GoInRun now = RunGoIn(true, 240, Invasions.InvadeHours + 0.5, third: Third), old = RunGoIn(true, 240, 0.01, inTime: false, third: Third);
        Console.WriteLine("GOIN3 " + now.Said);
        Console.WriteLine("GOIN3 " + old.Said);
        string[] arms = now.AfterFirst.Split(';');
        Assert.True(!now.OverAfterFirst && arms.Length >= 3 && arms[0].Contains(Arm) && arms[1].Contains(Arm) && !arms[2].Contains(Arm),
                    $"A and B still arms, the third let go ({now.AfterFirst})");
        Assert.True(now.Battles.Count > 0 && now.Battles[0].Arms.Count == 2 && now.Battles.All(b => b.Arms.Count(n => n != now.Battles[0].Arms[0] && n != now.Battles[0].Arms[1]) == 0),
                    $"A and B together in the first battle, the third in none ({now.Said})");
        Assert.True(now.Owner == "blue", $"Maizuru held ({now.Said})");
        // (The third, let go as too late, is never then given the guard against the landing: it keeps or takes other work.)
        Console.WriteLine($"GOIN3 the third's jobs: {string.Join("; ", now.ThirdJobs)}");
        Assert.True(now.ThirdJobs.All(j => !j.Contains("guard:maizuru")), $"the third never gets Maizuru's guard ({string.Join("; ", now.ThirdJobs)})");
        // (In this scene since the 0b follow-up the guard is not open to it with the rule off either; its proof: NoLateGroupIsSentToGuardAFallingBase.)
        Assert.True(old.AfterFirst.Split(';')[2].Contains(Arm), $"(the old rule: the third still an arm: {old.AfterFirst})");
    });

    public static void BelowEvenNobodyGoesInWhenTheLandingHolds() => Run(() =>
    {
        var (s, a, task) = ConvergeOnALanding();
        CampaignSim sim = s.Sim;
        TaskForce minsk = sim.State.TaskForces.First(t => t.Name == "Minsk Group");
        TaskForce frunze0 = s.Red;
        // (Red made whole: the Minsk group's ships back, Frunze's own already joined: far too strong for A and B together.)
        foreach (string name in new[] { "Kamchatka Submarine Flotilla", "Cam Ranh Squadron", "South Sea Fleet Escort Flotilla" })
            if (sim.State.TaskForces.FirstOrDefault(t => t.Name == name && t.Ships.Count > 0) is TaskForce more)
            {
                frunze0.Ships.AddRange(more.Ships.Where(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
                more.Ships.RemoveAll(h => !sim.Catalog.IsSubmarine(h.UnitIni));
            }
        Commander c = sim.AI.Commander;
        Assert.True(!CommandRules.Accepts(Stance.Hold, c.Strength(s.A) + c.Strength(s.B), c.Strength(s.Red)), $"(below even together: {c.Strength(s.A) + c.Strength(s.B):0} against {c.Strength(s.Red):0})");
        HoldOff(sim, s.Red, task);
        sim.State.Now = sim.State.Now.AddMinutes(1);
        sim.AI.CommandNow();
        Assert.True(!s.Ai.Tasks.OfType<InterceptTask>().Any(t => t.AttackId == a.Id && t.Released != default) && a.ReleasedAt == default,
                    $"nobody goes in ({Tasks(sim)}; {a.Why})");
    });

    // A base he runs himself (Andersen on direct control): nothing of it flies at the landing, the rule on or not.
    public static void HisOwnBaseIsUntouched() => Run(() =>
    {
        CampaignSim sim = World();
        TaskForce landing = Landing(sim, "guam", GeoPoint.Offset(At(sim, "guam"), 270, 250));
        Assert.True(!sim.State.Command.Automatic(sim.State.Command.NodeOfBase("andersen")), "(Andersen his own)");
        sim.AI.CommandNow();
        Assert.True(Strikes(sim, landing.Id).Count == 0 && sim.State.PendingFlights.Count == 0, $"nothing of Andersen's flies ({Tasks(sim)})");
    });

    // The enemy's commanders see no landing by the rule (theirs is their own Defend, unchanged: its own suites): a blue landing on Vladivostok
    // within 300 nm of it is none of red's LandingsOnUs, and its strike rules are as before.
    public static void TheEnemyIsUnchanged() => Run(() =>
    {
        CampaignSim sim = World();
        TaskForce arg = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Ships.Any(s => s.UnitIni.Contains("lha") || s.UnitIni.Contains("lpd") || s.UnitIni.Contains("lst")));
        Put(sim, arg, GeoPoint.Offset(At(sim, "vladivostok"), 180, 150));
        arg.Mission = new GroupMission { Kind = MissionKind.Invade, BaseId = "vladivostok", Point = At(sim, "vladivostok") };
        Assert.True(sim.AI.Commander.LandingsOnUs(sim.AI.View("red")).Count == 0, "red's commander: none");
        Assert.True(sim.AI.PlayerCommander.LandingsOnUs(sim.AI.View("blue")).Count == 0, "blue's: his own landing is no landing on him");
    });

    // --- Ships and lines (Pacific 1985's sectors) ---------------------------------------------------------------------------------

    // Every port's guard point (Missions.GuardPoint, where a guard holds off its base) is within InvadeNm (20 nm) of it on the tests' map: a
    // guard on station already stops the capture clock of a landing holding there. (Read, not changed by B2.)
    public static void AGuardOnStationSitsInsideTwentyNm()
    {
        CampaignSim sim = World();
        var far = new List<string>();
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase))
            if (sim.Missions.GuardPoint(b) is GeoPoint p && GeoPoint.DistanceNm(p, At(sim, b.id)) > Invasions.InvadeNm)
                far.Add($"{b.id} {GeoPoint.DistanceNm(p, At(sim, b.id)):0.0} nm");
        Assert.True(far.Count == 0, $"every port's guard point inside 20 nm ({string.Join(", ", far)})");
    }

    // The Sea of Japan's guardable bases and a place for the landing nearer another of them than Maizuru, within 300 nm of Maizuru.
    private static (BaseDefinition Other, GeoPoint At) NearerAnother(CampaignSim sim)
    {
        GeoPoint maizuru = At(sim, "maizuru");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.id != "maizuru" && sim.State.OwnerOf(b.id) == "blue" && sim.Missions.GuardPoint(b) != null
                                                                           && sim.State.Sectors.SectorAt(At(sim, b.id)) == "sea_of_japan")
                     .OrderBy(b => GeoPoint.DistanceNm(At(sim, b.id), maizuru)))
            for (double nm = 60; nm <= 120; nm += 20)
                for (int deg = 0; deg < 360; deg += 15)
                {
                    GeoPoint p = GeoPoint.Offset(At(sim, b.id), deg, nm);
                    if (sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan" && GeoPoint.DistanceNm(p, maizuru) <= 280
                        && GeoPoint.DistanceNm(p, maizuru) > nm + 30)
                        return (b, p);
                }
        return (null, default);
    }

    // A landing making for Maizuru, nearer another base of the Sea of Japan: Maizuru's guard given (its words naming Maizuru and the landing),
    // not the other's. The rule off: the nearest base's guard.
    public static void TheGuardIsOfTheBaseItMakesFor() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = World(sectors: true);
            var (other, at) = NearerAnother(sim);
            Assert.True(other != null, "(a place nearer another base of the sector)");
            TaskForce landing = Landing(sim, "maizuru", at);
            CommandNode region = Sector(sim, "sea_of_japan");
            sim.AI.CommandNow();
            CommandTree tree = sim.State.Command;
            List<CommandNode> run = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).ToList();
            string jobs = string.Join(", ", run.Select(n => $"{n.Job}: {n.Doing}"));
            CommandNode guard = run.FirstOrDefault(n => n.Job == "guard:maizuru");
            if (rule)
            {
                Assert.True(guard != null && guard.Work?.Kind == MissionKind.GuardBase && guard.Work.BaseId == "maizuru" && !run.Any(n => n.Job == $"guard:{other.id}"),
                            $"Maizuru's guard, not {other.id}'s ({jobs})");
                // (Its order's words kept while it sails out of port; the order line said once.)
                Assert.True(guard.Doing.StartsWith("ordered by Sea of Japan (") && guard.Doing.EndsWith(" to defend Maizuru against the landing"), guard.Doing);
                TaskForce guardGroup = sim.State.TaskForces.First(t => t.Id == guard.MoverId);
                Assert.True(sim.State.Messages.Count(m => m.Text.StartsWith("Sea of Japan (") && m.Text.EndsWith($"): {guardGroup.Name} to defend Maizuru against the landing.")) == 1,
                            string.Join(" | ", sim.State.Messages.Where(m => m.Text.Contains(guardGroup.Name)).Select(m => m.Text)));
                Assert.True(GeoPoint.DistanceNm(guard.Work.Point, At(sim, "maizuru")) <= Invasions.InvadeNm, "its place inside 20 nm of Maizuru");
            }
            else
                Assert.True(guard == null && run.Any(n => n.Job == $"guard:{other.id}"), $"rule off: {other.id}'s guard ({jobs})");
        }
    });

    // ((0a's own test) A landing holding off Maizuru (its clock running, its port's groups gone to Kure): no group of
    // the Sea of Japan can close on it before the base falls (Rhythm.ClosingHours beyond Invasions.HoursToGo), so none is given its guard; each
    // keeps or takes other work. Off (Commander.GuardInTime): one is sent to guard Maizuru.
    public static void NoLateGroupIsSentToGuardAFallingBase() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.GuardInTime = rule;
            try
            {
                CampaignSim sim = World(sectors: true);
                TaskForce landing = Landing(sim, "maizuru", GeoPoint.Offset(At(sim, "maizuru"), 0, 100));
                InvasionTask task = BaseDefenceTests.Red(sim).Tasks.OfType<InvasionTask>().Last(t => t.MoverId == landing.Id);
                HoldOff(sim, landing, task);
                CommandNode region = Sector(sim, "sea_of_japan");
                CommandTree tree = sim.State.Command;
                var held = sim.Invasions.Holds().First(h => h.TaskForce == landing);
                sim.State.Now = sim.State.Now.AddMinutes(1);
                sim.AI.CommandNow();
                List<CommandNode> run = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).ToList();
                string jobs = string.Join(", ", run.Select(n => $"{sim.State.TaskForces.First(t => t.Id == n.MoverId).Name}: {n.Job} "
                                                               + $"({sim.AI.Rhythm?.ClosingHours(sim.State.TaskForces.First(t => t.Id == n.MoverId), landing):0.0} h to close)"));
                Console.WriteLine($"LATEGUARD rule {(rule ? "on" : "off")}, {Invasions.HoursToGo(held.Since, sim.State.Now):0.0} h to go (the landing is {landing.Id}): {jobs}");
                string hunt = $"{Commander.InterceptJob}{landing.Id}";
                List<string> said = sim.State.Messages.Where(m => m.SideId == "blue" && m.Text.StartsWith("Sea of Japan (")).Select(m => m.Text).ToList();
                Console.WriteLine($"LATEGUARD rule {(rule ? "on" : "off")}, the sector's lines: {string.Join(" | ", said)}");
                if (rule)
                {
                    Assert.True(run.All(n => n.Job != "guard:maizuru" && n.Job != hunt), $"nobody too late sent to guard Maizuru or at the landing ({jobs})");
                    Assert.True(said.All(t => !t.Contains("against the landing") && !t.Contains(landing.Name) && !t.Contains("reported contact")), $"nothing said about the landing ({string.Join(" | ", said)})");
                }
                else
                    Assert.True(run.Any(n => n.Job == "guard:maizuru" || n.Job == hunt), $"(off: one sent to guard it or at the landing: {jobs})");
            }
            finally
            {
                Commander.GuardInTime = true;
            }
        }
    });

    // One group free in the Sea of Japan, a red surface group threatening another of its bases (whose guard comes first by its key) and the
    // landing making for Maizuru: the group to Maizuru. The rule off: to the other base.
    public static void TheLandingsGuardComesFirst() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = World(sectors: true);
            CommandTree tree = sim.State.Command;
            CommandNode region = Sector(sim, "sea_of_japan");
            BaseDefinition before = sim.State.Definition.bases.Where(b => string.CompareOrdinal(b.id, "maizuru") < 0 && sim.State.OwnerOf(b.id) == "blue" && sim.Missions.GuardPoint(b) != null
                                                                          && sim.State.Sectors.SectorAt(At(sim, b.id)) == "sea_of_japan")
                .OrderBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
            Assert.True(before != null, "(a base of the sector before Maizuru by its key)");
            // (One group of the sector's: the rest given to no sector.)
            List<TaskForce> run = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => sim.State.TaskForces.First(t => t.Id == n.MoverId)).ToList();
            TaskForce one = run.OrderByDescending(t => sim.AI.Commander.Strength(t)).First();
            // ((Must-fix 1) Strong enough for the landing itself: the others' ships joined to it, and red's aircraft far off in Kamchatka, so
            // that no air of red's joins the landing's fight, Commander.JoinsAt.)
            foreach (Squadron squadron in sim.State.Squadrons.Where(s => s.SideId == "red"))
                squadron.BaseId = "yelizovo";
            foreach (TaskForce t in run.Where(t => t != one))
            {
                one.Ships.AddRange(t.Ships);
                t.Ships.Clear();
                tree.AssignToSector(sim.State, t.Id, null);
            }
            tree.Sync(sim.State);
            GeoPoint landAt = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 200))
                .Where(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan"
                            && sim.State.Definition.bases.Where(b => sim.State.OwnerOf(b.id) == "blue" && sim.Missions.GuardPoint(b) != null).All(b => b.id == "maizuru" || GeoPoint.DistanceNm(p, At(sim, b.id)) > GeoPoint.DistanceNm(p, At(sim, "maizuru"))))
                .OrderByDescending(p => GeoPoint.DistanceNm(p, At(sim, before.id))).First();
            TaskForce landing = Landing(sim, "maizuru", landAt);
            TaskForce red = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
            // (The two red groups far apart, neither joining the other's fight: Commander.JoinsAt.)
            GeoPoint redAt = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, before.id), i * 15, 60))
                .Where(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && GeoPoint.DistanceNm(p, At(sim, "maizuru")) > GeoPoint.DistanceNm(p, At(sim, before.id)) + 40)
                .OrderByDescending(p => GeoPoint.DistanceNm(p, landAt)).First();
            Put(sim, red, redAt);
            while (red.Ships.Count > 1 && !CommandRules.Accepts(Stance.Hold, sim.AI.Commander.Strength(one), sim.AI.Commander.Strength(red)))
                red.Ships.RemoveAt(red.Ships.Count - 1);
            tree.NodeOf(one.Id).ReassignedAt = default;
            sim.AI.CommandNow();
            string job = tree.NodeOf(one.Id).Job;
            Assert.True(job == (rule ? "guard:maizuru" : $"guard:{before.id}"), $"rule {(rule ? "on: Maizuru" : $"off: {before.id}")} ({job}; {tree.NodeOf(one.Id).Doing}; "
                        + $"ours {sim.AI.Commander.Strength(one):0}, landing {sim.AI.Commander.Strength(landing):0} at {landAt.Lat:F1},{landAt.Lon:F1}, red {sim.AI.Commander.Strength(red):0}, "
                        + $"joins at landing {sim.AI.PlayerCommander.JoinsAt(sim.AI.View("blue"), landAt, sim.AI.Commander.Strength(one), except: landing.Id):0}, "
                        + "red's)");
        }
    });

    // The real loop: the landing 45 nm off Maizuru, its defences ashore down, no ship of ours in its port; the Sea of Japan on Automatic: its
    // guard holds off Maizuru, the clock stops while it is within 20 nm, Maizuru still ours 10 h on. The sector under his direct control (no
    // guard): Maizuru falls.
    public static void TheGuardStopsTheCaptureClock() => Run(() =>
    {
        foreach (bool automatic in new[] { true, false })
        {
            CampaignSim sim = World(sectors: true);
            CommandTree tree = sim.State.Command;
            foreach (TaskForce t in sim.State.TaskForces.Where(t => t.SideId == "blue" && t.PortId == "maizuru").ToList())
            {
                t.PortId = "kure";
                t.Position = At(sim, "kure");
            }
            TaskForce landing = Landing(sim, "maizuru", Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 45)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)));
            TestWorld.DestroyDefences(sim, "maizuru");
            if (automatic)
            {
                CommandNode region = Sector(sim, "sea_of_japan");
                // (A guard at sea some 80 nm off: the sector's one group.)
                List<TaskForce> run = tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).Select(n => sim.State.TaskForces.First(t => t.Id == n.MoverId)).ToList();
                TaskForce guard = run.OrderByDescending(t => sim.AI.Commander.Strength(t)).First();
                foreach (TaskForce t in run.Where(t => t != guard))
                    tree.AssignToSector(sim.State, t.Id, null);
                Put(sim, guard, Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 80)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan"));
                tree.Sync(sim.State);
            }
            for (int step = 0; step < 6 * 10 && sim.State.OwnerOf("maizuru") == "blue"; step++)
            {
                sim.State.PendingEngagement = null;
                sim.Advance(sim.State.Now.AddMinutes(10));
            }
            string said = string.Join(" | ", sim.State.Messages.Where(m => m.SideId == "blue" && m.Kind == MessageKind.Landing || m.Text.Contains("Maizuru")).Select(m => m.Text).Take(12));
            // (Guarded, its guard either fights the landing off or sits within 20 nm of it: the clock stopped, or the landing called off.)
            if (automatic)
                Assert.True(sim.State.OwnerOf("maizuru") == "blue" && sim.State.Messages.Any(m => m.SideId == "blue" && (m.Text.StartsWith("The enemy landing's hold off Maizuru is stopped")
                                                                                                                       || m.Text.Contains("the enemy landing on Maizuru is called off"))),
                            $"guarded: Maizuru holds ({said})");
            else
                Assert.True(sim.State.OwnerOf("maizuru") == "red", $"no guard: Maizuru falls ({said})");
        }
    });

    // The landing too strong for any group of ours, even together, 40 nm off Maizuru; the Sea of Japan's groups free and Misawa's B-52s on
    // Hold: nobody goes in (no guard given, no attack, no chase), a shadow or nothing, and the B-52s strike; one line, once, over three rounds.
    public static void TooStrongNobodyGoesInTheAirStrikes() => Run(() =>
    {
        CampaignSim sim = World(sectors: true);
        CommandTree tree = sim.State.Command;
        sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "misawa";
        Logistics.AddAircraftStores(sim.State.StockOf("misawa"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
        TaskForce landing = Landing(sim, "maizuru", Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 40)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM)));
        foreach (string name in new[] { "Frunze Group", "Minsk Group" })
        {
            TaskForce escort = sim.State.TaskForces.First(t => t.Name == name);
            landing.Ships.AddRange(escort.Ships);
            escort.Ships.Clear();
        }
        CommandNode region = Sector(sim, "sea_of_japan");
        Base(sim, "misawa", Stance.Hold);
        List<TaskForce> ours = tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n)).Select(n => sim.State.TaskForces.First(t => t.Id == n.MoverId)).ToList();
        Assert.True(ours.Count > 0 && !CommandRules.Accepts(Stance.Hold, ours.Sum(t => sim.AI.Commander.Strength(t)), sim.AI.Commander.Strength(landing)),
                    $"(too strong for all of them together: {ours.Sum(t => sim.AI.Commander.Strength(t)):0} against {sim.AI.Commander.Strength(landing):0})");
        for (int round = 0; round < 3; round++)
        {
            sim.AI.CommandNow();
            sim.State.Now = sim.State.Now.AddMinutes(30);
        }
        SideAiState ai = tree.Memory;
        Assert.True(!tree.Nodes.Any(n => n.Work?.Kind == MissionKind.GuardBase && n.Work.BaseId == "maizuru"), $"no guard at below even ({string.Join(", ", tree.Children(region).Select(n => n.Job))})");
        Assert.True(!ai.Tasks.Any(t => t is InterceptTask { Shadow: false } i && i.TargetId == landing.Id || t is CommandChaseTask c && c.TargetId == landing.Id),
                    $"nobody goes in ({Tasks(sim)})");
        Assert.True(Strikes(sim, landing.Id).Any(t => sim.State.Squadron(t.SquadronId).BaseId == "misawa") || ai.Struck.ContainsKey(landing.Id), $"the B-52s strike ({Tasks(sim)})");
        // (A shadow at most and the B-52s' strikes: the sector says nothing (no group goes in; the strike's own
        // line speaks). Its line's level and place: BelowEvenWithTheStrongGroupNobodyGoesIn.)
        List<string> lines = Lines(sim);
        Assert.True(lines.Count == 0 && sim.State.Messages.Any(m => m.Text.StartsWith("Misawa AB (") && m.Text.Contains("air strike on")), string.Join(" | ", lines));
    });

    // Nothing of ours can act (the Sea of Japan with no group, no base on Automatic): "nothing able to defend" once over two rounds; then Misawa's
    // B-52s on Automatic (a save and load between): they strike, and the sector says nothing more (B2's follow-up: its line only once a
    // group is sent). The rule off: no line at all.
    public static void NothingInReachThenAllForcesAcrossASave() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            CampaignSim sim = World(sectors: true);
            CommandTree tree = sim.State.Command;
            CommandNode region = Sector(sim, "sea_of_japan");
            foreach (CommandNode n in tree.Children(region).Where(n => n.Level == CommandLevel.TaskForce).ToList())
                tree.AssignToSector(sim.State, n.MoverId, null);
            tree.Sync(sim.State);
            sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "misawa";
            Logistics.AddAircraftStores(sim.State.StockOf("misawa"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
            GeoPoint at = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 200)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan");
            TaskForce landing = Landing(sim, "maizuru", at);
            sim.AI.CommandNow();
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
            if (!rule)
            {
                Assert.True(Lines(sim).Count == 0, "rule off: nothing said");
                continue;
            }
            Assert.True(Lines(sim).SequenceEqual(new[] { Lines(sim).FirstOrDefault() }) && Lines(sim)[0].StartsWith("Sea of Japan (") && Lines(sim)[0].EndsWith("): nothing able to defend Maizuru."),
                        string.Join(" | ", Lines(sim)));
            CampaignSim again = Reloaded(sim);
            Assert.True(again.State.Command.Memory.LandingsUnmetTold.Contains(Invasions.ApproachKey(landing.Id, "maizuru")), "the mark read back");
            Base(again, "misawa", Stance.Hold);
            for (int round = 0; round < 3; round++)
            {
                again.State.Now = again.State.Now.AddMinutes(30);
                again.AI.CommandNow();
            }
            // ((B2 follow-up) Aircraft alone: the sector says nothing more (the strike's own line speaks).)
            List<string> lines = Lines(again);
            Assert.True(lines.Count == 1, string.Join(" | ", lines));
            Assert.True(Strikes(again, landing.Id).Count > 0 || again.State.Command.Memory.Tasks.OfType<AirMissionTask>().Any(t => t.Mission == AirMission.Spot && t.TargetId == landing.Id),
                        $"Misawa's at it ({Tasks(again)})");
        }
    });

    // Under the fog, a landing his side holds no contact on: the commanders act on the truth, but no line, Doing or order names it, its ships or
    // its strength: "defend Maizuru", "reinforcing Maizuru." (B2's follow-up: no "against the landing"), "air strike on an enemy group".
    public static void AnUnheldLandingIsNamedNowhere() => Run(() =>
    {
        CampaignSim sim = World(sectors: true, fog: true);
        CommandTree tree = sim.State.Command;
        sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "misawa";
        Logistics.AddAircraftStores(sim.State.StockOf("misawa"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
        GeoPoint at = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 200)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan");
        TaskForce landing = Landing(sim, "maizuru", at);
        sim.State.IntelOf("blue").Contacts.Clear();
        // (A spotter of ours holding it without a contact of his side: the raid may fly, its line still unnamed.)
        sim.State.IntelOf("blue").Spotted[landing.Id] = sim.State.Now;
        Sector(sim, "sea_of_japan");
        Base(sim, "misawa", Stance.Hold);
        int from = sim.State.Messages.Count;
        sim.AI.CommandNow();
        Assert.True(!sim.State.IntelOf("blue").Contacts.ContainsKey(landing.Id), "(still not held)");
        var names = new List<string> { landing.Name, "landing force", "landing group", "against the landing" };
        names.AddRange(landing.Ships.Select(s => s.Name).Where(n => !string.IsNullOrEmpty(n)));
        IEnumerable<string> texts = sim.State.Messages.Skip(from).Where(m => m.SideId == "blue").Select(m => m.Text)
            .Concat(tree.Nodes.Select(n => n.Doing ?? ""))
            .Concat(sim.State.TaskForces.Where(t => t.SideId == "blue").Select(t => sim.Missions.Describe(t) ?? ""));
        List<string> leaks = texts.Where(t => names.Any(n => t.Contains(n))).ToList();
        Assert.True(leaks.Count == 0, $"named nowhere ({string.Join(" | ", leaks)})");
        Assert.True(Lines(sim).Count == 1 && Lines(sim)[0].EndsWith("): reinforcing Maizuru."), string.Join(" | ", Lines(sim)));
        Assert.True(tree.Nodes.Any(n => n.Job == "guard:maizuru" && n.Doing.EndsWith(" to defend Maizuru")), $"its guard's words ({string.Join(", ", tree.Nodes.Where(n => n.Job != null).Select(n => $"{n.Job}: {n.Doing}"))})");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("Misawa AB (") && m.Text.EndsWith("): air strike on an enemy group.")), $"the strike's line ({Tasks(sim)})");
    });

    // A save between the first round and the next: the guard, the strike and the line's mark read back; the next round says nothing again.
    public static void SaveAndLoadInTheMiddle() => Run(() =>
    {
        CampaignSim sim = World(sectors: true);
        sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "misawa";
        Logistics.AddAircraftStores(sim.State.StockOf("misawa"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
        GeoPoint at = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 200)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan");
        TaskForce landing = Landing(sim, "maizuru", at);
        Sector(sim, "sea_of_japan");
        Base(sim, "misawa", Stance.Hold);
        sim.AI.CommandNow();
        Assert.True(Lines(sim).Count == 1 && Strikes(sim, landing.Id).Count == 1 && sim.State.Command.Nodes.Any(n => n.Job == "guard:maizuru"), $"(acted, told: {Tasks(sim)}; {string.Join(" | ", Lines(sim))})");
        CampaignSim again = Reloaded(sim);
        Assert.True(again.State.Command.Memory.LandingsTold.Contains(Invasions.ApproachKey(landing.Id, "maizuru")) && Strikes(again, landing.Id).Count == 1
                    && again.State.Command.Nodes.Any(n => n.Job == "guard:maizuru"), "read back");
        again.State.Now = again.State.Now.AddMinutes(30);
        again.AI.CommandNow();
        Assert.True(Lines(again).Count == 1, $"nothing said again ({string.Join(" | ", Lines(again))})");
    });

    // A typical landing in the real loop, 36 h: red's Amphibious Group (4 ships) from 280 nm off Maizuru sailing in, the Sea of Japan and
    // Misawa's B-52s on Defend (the most careful stance). The rule on: a shadow (the flotilla too weak for it), the B-52s strike, Maizuru held;
    // "reinforcing" said before the strike's line only once a group goes in. The rule off: the nearest base's guard (Niigata), no strike (Defend), told nothing. ((B4) Off with
    // B4's rule 1 too: the landing's route to Maizuru passes within 300 nm of Misawa, a group coming at it, which Defend now strikes.)
    public static void ATypicalLandingInTheRealLoop() => Run(() =>
    {
        foreach (bool rule in new[] { true, false })
        {
            Commander.LandingDefence = rule;
            Commander.ComingStrikes = rule;
            CampaignSim sim = World(sectors: true);
            CommandTree tree = sim.State.Command;
            sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing").BaseId = "misawa";
            Logistics.AddAircraftStores(sim.State.StockOf("misawa"), sim.Catalog, sim.Catalog.Aircraft("usaf_b-52g"), 6);
            GeoPoint at = Enumerable.Range(0, 24).Select(i => GeoPoint.Offset(At(sim, "maizuru"), i * 15, 280)).First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == "sea_of_japan");
            TaskForce landing = Landing(sim, "maizuru", at);
            Sector(sim, "sea_of_japan", Stance.Defend);
            Base(sim, "misawa", Stance.Defend);
            int from = sim.State.Messages.Count;
            DateTime t0 = sim.State.Now;
            var struck = new List<string>();
            var sent = new HashSet<string>();
            double fellAt = -1;
            int steps = 6 * 36;
            for (int step = 0; step < steps; step++)
            {
                if (sim.State.PendingEngagement is Engagement e)
                {
                    if (e.Landing != null)
                        sim.Invasions.LeaveToGarrison(e);
                    else
                        sim.State.PendingEngagement = null;
                }
                sim.Advance(sim.State.Now.AddMinutes(10));
                foreach (AirMissionTask t in tree.Memory.Tasks.OfType<AirMissionTask>().Where(t => t.Mission == AirMission.Strike && t.TargetId == landing.Id))
                    if (!struck.Contains($"{t.Id}"))
                        struck.Add($"{t.Id}");
                foreach (CommandNode n in tree.Nodes.Where(n => n.Work?.Kind == MissionKind.GuardBase && n.Work.BaseId == "maizuru"))
                    sent.Add(sim.State.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)?.Name ?? "?");
                foreach (AiTask t in tree.Memory.Tasks.Where(t => t is InterceptTask i && i.TargetId == landing.Id))
                    sent.Add((sim.State.TaskForces.FirstOrDefault(g => g.Id == t.MoverId)?.Name ?? "?") + (((InterceptTask)t).Shadow ? " (shadow)" : " (arm)"));
                if (fellAt < 0 && sim.State.OwnerOf("maizuru") != "blue")
                    fellAt = step / 6.0;
                if (!sim.State.TaskForces.Contains(landing) || landing.Ships.Count == 0)
                    break;
            }
            List<string> said = sim.State.Messages.Skip(from).Where(m => m.SideId == "blue").Select(m => m.Text).ToList();
            string what = $"rule {(rule ? "on" : "off")}: strikes {struck.Count}; sent {string.Join(", ", sent)}; fell at {fellAt:0.0} h; landing ships left {landing.Ships.Count}; "
                          + $"{(sim.State.Now - t0).TotalHours:0} h; {string.Join(" | ", said.Where(t => t.StartsWith("Sea of Japan") || t.StartsWith("Misawa AB (") || t.StartsWith("Battle") || t.StartsWith("After the battle")))}";
            int all = said.FindIndex(t => t.EndsWith("): reinforcing Maizuru against the landing.")), strikeLine = said.FindIndex(t => t.StartsWith("Misawa AB (") && t.Contains("air strike on"));
            // ((Must-fix 1) No flotilla alone at even odds against the landing: a shadow, not a guard that breaks off "outmatched" as it closes.)
            // (The line once a group goes in, before the strike's line; only a shadow at it (this scene: the
            // flotilla shadows, too weak to engage) and the B-52s strike: the sector says nothing.)
            bool groupIn = sent.Any(n => !n.EndsWith(" (shadow)"));
            if (rule)
                Assert.True(struck.Count >= 1 && sent.Count >= 1 && fellAt < 0 && said.Count(t => t.EndsWith("): reinforcing Maizuru against the landing.")) == (groupIn ? 1 : 0)
                            && (!groupIn || all >= 0 && all < strikeLine) && !said.Any(t => t.Contains("nothing able to defend"))
                            && !said.Any(t => t.Contains("broke off (outmatched")), what);
            else
                Assert.True(struck.Count == 0 && sent.Count == 0 && all < 0 && said.Any(t => t.EndsWith(" to guard Niigata.")), what);
        }
    });

    // --- A strong group too (B2's follow-up: the closest reinforcements sent, and important groups too until it is
    // enough to stop the landing, never every ship) -------------------------------

    // A3's converge scene (A of the Sea of Japan some 214 nm off red, B of another sector at 219 nm, destroyers and frigates only, grown until
    // together, not alone, at even odds against red) with red a landing making for Maizuru (the Amphibious Group's landing ships joined to it,
    // one warship left), held where it is, and a third group C of the Sea of Japan's at sea `cNm` from red, holding a cruiser (the weakest of
    // the pool's) unless `cruiser` is false, not at even odds alone:
    // - plain: C the cruiser (and nothing more) or, with no cruiser, destroyers until stronger than A and B by rating;
    // - `aAlone`: A grown until at even odds alone;
    // - `cAlone`: C grown until at even odds alone;
    // - `needed`: a fourth group D (a single destroyer of the Sea of Japan's) at 225 nm, red made stronger until A, B and D together are below
    //   even, then C grown until A and C together are at even odds (C still not alone): the closest cannot do it without C.
    private static (AlliedConvergeTests.Scene S, TaskForce C, InvasionTask Task) StrongScene(double cNm, bool cAlone = false, bool aAlone = false, bool cruiser = true, bool needed = false)
    {
        var (s, c3, task, _) = StrongScene4(cNm, cAlone, aAlone, cruiser, needed);
        return (s, c3, task);
    }

    private static (AlliedConvergeTests.Scene S, TaskForce C, InvasionTask Task, TaskForce D) StrongScene4(double cNm, bool cAlone = false, bool aAlone = false, bool cruiser = true, bool needed = false)
    {
        AlliedConvergeTests.Scene s = AlliedConvergeTests.Make();
        CampaignSim sim = s.Sim;
        CommandTree tree = s.Tree;
        sim.State.Definition.ground.lift["wp_bdk_ivan_rogov"] = 2;
        sim.State.Definition.ground.lift["wp_bdk_ropucha"] = 2;
        TaskForce amph = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        List<Hull> lift = amph.Ships.Where(h => sim.Invasions.LiftOf(h) > 0).ToList();
        amph.Ships.RemoveAll(lift.Contains);
        s.Red.Ships.AddRange(lift);
        while (s.Red.Ships.Count(h => sim.Invasions.LiftOf(h) == 0) > 1)
            s.Red.Ships.Remove(s.Red.Ships.Last(h => sim.Invasions.LiftOf(h) == 0));
        Commander c = sim.AI.Commander;
        bool Warship(Hull h) => !sim.Catalog.IsSubmarine(h.UnitIni) && sim.Invasions.LiftOf(h) == 0 && !sim.Catalog.Ship(h.UnitIni).HasRole("Carrier") && !sim.Catalog.Ship(h.UnitIni).HasRole("CVS");
        bool BigGun(Hull h) => UnitCategories.OfShip(h.UnitIni, sim.Catalog.Ship(h.UnitIni)?.TypeAbbr, false) is "Battleships" or "Cruisers";
        // (D: a spare single of Escort Flotilla 3, not a guard.)
        TaskForce d = needed ? sim.State.TaskForces.Where(t => t.Name.StartsWith("Escort Flotilla 3 ") && !s.Guards.Contains(t) && t.Ships.Count == 1 && !t.Ships.Any(BigGun) && tree.NodeOf(t.Id) != null)
            .OrderBy(t => t.Id).First() : null;
        bool Other(TaskForce t) => t.SideId == "blue" && t != s.A && t != s.B && t != d && !s.Guards.Contains(t) && t.Convoy == null;
        TaskForce third = sim.State.TaskForces.Where(t => Other(t) && t.Ships.Count > 0 && t.Ships.All(Warship) && tree.NodeOf(t.Id) != null).OrderBy(t => t.Id).First();
        List<Hull> all = third.Ships.Concat(sim.State.TaskForces.Where(t => Other(t) && t != third && !t.Ships.Any(h => sim.Catalog.Ship(h.UnitIni).HasRole("Carrier")))
                                                .SelectMany(t => t.Ships.Where(Warship))).ToList();
        var pool = new Queue<Hull>(all.Where(h => !BigGun(h)));
        // (Cruisers from a carrier's group too: the carriers' escorts are where his side's cruisers are.)
        List<Hull> big = sim.State.TaskForces.Where(Other).SelectMany(t => t.Ships.Where(h => Warship(h) && BigGun(h))).OrderBy(h => c.Strength(new TaskForce { Ships = { h } })).ToList();
        third.Ships.Clear();
        Hull Take(Hull h = null)
        {
            h ??= pool.Dequeue();
            sim.State.TaskForces.FirstOrDefault(t => t.Ships.Contains(h))?.Ships.Remove(h);
            return h;
        }
        bool Even(double ours) => CommandRules.Accepts(Stance.Hold, ours, c.Strength(s.Red));
        for (int i = 0; !Even(c.Strength(s.A) + c.Strength(s.B)) && pool.Count > 0; i++)
            (i % 2 == 0 ? s.A : s.B).Ships.Add(Take());
        while (aAlone && !Even(c.Strength(s.A)) && pool.Count > 0)
            s.A.Ships.Add(Take());
        double most = Math.Max(c.Strength(s.A), c.Strength(s.B));
        Commander mine = sim.AI.PlayerCommander;
        var blue = sim.AI.View("blue");
        if (cruiser)
        {
            Assert.True(big.Count > 0, "(a cruiser or battleship in the pool)");
            third.Ships.Add(Take(big[0]));
        }
        if (needed)
        {
            // (Red stronger until A, B and D together are below even, then C until A and C together are at even odds.)
            foreach (Hull h in sim.State.TaskForces.Where(t => t.SideId == "red" && t != s.Red && t.Convoy == null).SelectMany(t => t.Ships.Where(x => !sim.Catalog.IsSubmarine(x.UnitIni) && sim.Invasions.LiftOf(x) == 0)).ToList())
            {
                if (!Even(c.Strength(s.A) + c.Strength(s.B) + c.Strength(d)))
                    break;
                sim.State.TaskForces.First(t => t.Ships.Contains(h)).Ships.Remove(h);
                s.Red.Ships.Add(h);
            }
            while (!Even(c.Strength(s.A) + c.Strength(third)) && pool.Count > 0)
                third.Ships.Add(Take());
        }
        // (`cAlone`: at even odds alone with what would join the landing where it is, as the sector's guard pick weighs it.)
        else if (cAlone)
            while (!Even(c.Strength(third) - mine.JoinsAt(blue, s.Red.Position, c.Strength(third), except: s.Red.Id)) && pool.Count > 0)
                third.Ships.Add(Take());
        else if (!cruiser)
            while (c.Strength(third) <= most && pool.Count > 0)
                third.Ships.Add(Take());
        sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Ships.Count == 0 && t != s.A && t != s.B && t != third && t != d);
        // (C's place: in the Sea of Japan, where nothing of red's would join a fight with it (red's fields far), apart from A.)
        GeoPoint at = Enumerable.Range(0, 72).Select(i => GeoPoint.Offset(s.Red.Position, i * 5, cNm))
            .Where(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == s.Region.SectorId && GeoPoint.DistanceNm(p, s.A.Position) > 100)
            .OrderBy(p => mine.JoinsAt(blue, p, c.Strength(third))).First(p => sim.Nav.FindPath(p, s.Red.Position) != null);
        // (A the nearer of the two small ones: 5 nm nearer red than B on its own bearing, both still beyond red's join range (Make's 210 nm),
        // so that neither counts as joining the other's fight.)
        double aNm = GeoPoint.DistanceNm(s.Red.Position, s.B.Position) - 5;
        GeoPoint aIn = GeoPoint.Offset(s.Red.Position, GeoPoint.BearingDeg(s.Red.Position, s.A.Position), aNm);
        if (aNm > 210 && sim.Nav.IsOpenWater(aIn, NavGrid.OpenWaterDepthM))
            Put(sim, s.A, aIn);
        Put(sim, third, at);
        foreach (Hull h in third.Ships)
            h.Fuel = 1;
        tree.AssignToSector(sim.State, third.Id, s.Region.SectorId);
        if (d != null)
        {
            GeoPoint dAt = Enumerable.Range(0, 72).Select(i => GeoPoint.Offset(s.Red.Position, i * 5, 225))
                .Where(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.State.Sectors.SectorAt(p) == s.Region.SectorId && GeoPoint.DistanceNm(p, s.A.Position) > 60 && GeoPoint.DistanceNm(p, at) > 60)
                .OrderBy(p => mine.JoinsAt(blue, p, c.Strength(d))).First(p => sim.Nav.FindPath(p, s.Red.Position) != null);
            Put(sim, d, dAt);
            tree.AssignToSector(sim.State, d.Id, s.Region.SectorId);
        }
        tree.Sync(sim.State);
        tree.NodeOf(third.Id).ReassignedAt = default;
        if (d != null)
            tree.NodeOf(d.Id).ReassignedAt = default;
        s.Ai?.Tasks.RemoveAll(t => t.MoverId == third.Id);
        double sa = c.Strength(s.A), sb = c.Strength(s.B), sc = c.Strength(third), sd = d == null ? 0 : c.Strength(d);
        string figures = $"(the strengths: A {sa:0}, B {sb:0}, C {sc:0} ({(third.Ships.Any(BigGun) ? "a cruiser or battleship" : "no cruiser")}), D {sd:0} against red {c.Strength(s.Red):0})";
        Assert.True(third.Ships.Any(BigGun) == cruiser && !s.A.Ships.Any(BigGun) && !s.B.Ships.Any(BigGun), figures);
        if (needed)
            Assert.True(!Even(sa + sb + sd) && Even(sa + sc) && !Even(sc), figures);
        else
            Assert.True(Even(sa + sb) && Even(Math.Max(sa, sb)) == aAlone && (cruiser || sc > Math.Max(sa, sb)) && Even(sc) == cAlone, figures);
        var task = new InvasionTask { MoverId = s.Red.Id, BaseId = "maizuru", NotBefore = DateTime.MaxValue };
        BaseDefenceTests.Red(sim).Tasks.Add(task);
        Assert.True(GeoPoint.DistanceNm(s.Red.Position, At(sim, "maizuru")) <= Commander.ThreatNm, "(within 300 nm of Maizuru)");
        return (s, third, task, d);
    }

    private static string StrongFigures(AlliedConvergeTests.Scene s, TaskForce c3) =>
        string.Join(", ", new[] { ("A", s.A), ("B", s.B), ("C", c3) }.Select(x => $"{x.Item1} {x.Item2.Name} {s.Sim.AI.Commander.Strength(x.Item2):0} at {GeoPoint.DistanceNm(x.Item2.Position, s.Red.Position):0} nm "
                                                                                     + $"(job {s.Tree.NodeOf(x.Item2.Id)?.Job ?? "none"}, task {s.Ai?.TaskOf(x.Item2.Id)?.Describe(s.Sim.State) ?? "none"})"))
        + $"; red {s.Sim.AI.Commander.Strength(s.Red):0}";

    // Who is at the landing: the converge's arms, a chase of it, the guard of Maizuru and the sector's own intercept of it, by the scene's
    // letters (D too when the scene has it).
    private static List<string> AtTheLanding(AlliedConvergeTests.Scene s, TaskForce c3, TaskForce d = null)
    {
        var at = new List<string>();
        foreach (var (letter, g) in new[] { ("A", s.A), ("B", s.B), ("C", c3), ("D", d) })
            if (g != null && (s.Ai.TaskOf(g.Id) is InterceptTask { Shadow: false, Homeward: false } t && t.TargetId == s.Red.Id || s.Tree.NodeOf(g.Id)?.Job?.StartsWith("guard:maizuru") == true
                              || s.Tree.NodeOf(g.Id)?.Job == $"{Commander.InterceptJob}{s.Red.Id}"))
                at.Add(letter);
        return at;
    }

    // The strong group's own chase, sent besides the closest (AlliedLandingDefence.StrongToo): no attack of a converge.
    private static bool Reinforcing(AlliedConvergeTests.Scene s, TaskForce g) =>
        s.Ai.TaskOf(g.Id) is InterceptTask { AttackId: 0, Shadow: false, Homeward: false } t && t.TargetId == s.Red.Id && t.Why == "reinforcing against the landing";

    private static string Arms(AlliedConvergeTests.Scene s, TimedAttack a) =>
        a == null ? "none" : string.Join(", ", a.ArmIds.Select(id => s.Sim.State.TaskForces.First(t => t.Id == id).Name));

    private static TimedAttack Attack(AlliedConvergeTests.Scene s) => s.Ai.Rhythm.Attacks.FirstOrDefault(x => x.Sector != 0 && x.Over == default && !x.Shadowing);

    // Stepped on up to `hours` (the real loop): the battles with the landing (hours from now; the scene's groups present), until it is gone.
    private static List<string> Battles(AlliedConvergeTests.Scene s, TaskForce c3, double hours, TaskForce d = null)
    {
        CampaignSim sim = s.Sim;
        DateTime t0 = sim.State.Now;
        int reports = sim.State.Reports.Count;
        var battles = new List<string>();
        for (int i = 0; i < 6 * hours && sim.State.TaskForces.Contains(s.Red) && s.Red.Ships.Count > 0; i++)
        {
            if (sim.State.PendingEngagement is Engagement e)
            {
                if (e.Landing != null)
                    sim.Invasions.LeaveToGarrison(e);
                else
                    sim.State.PendingEngagement = null;
            }
            sim.Advance(sim.State.Now.AddMinutes(10));
            foreach (BattleReport r in sim.State.Reports.Skip(reports))
            {
                List<string> present = new[] { ("A", s.A), ("B", s.B), ("C", c3), ("D", d) }.Where(x => x.Item2 != null && r.Player?.Present.Any(p => p.StartsWith(x.Item2.Name + ":")) == true)
                    .Select(x => x.Item1).ToList();
                if (present.Count > 0)
                    battles.Add($"{(sim.State.Now - t0).TotalHours:0.0} h [{string.Join(" + ", present)}]");
            }
            reports = sim.State.Reports.Count;
        }
        battles.Add($"landing ships left {s.Red.Ships.Count(h => sim.Invasions.LiftOf(h) > 0)}, Maizuru {sim.State.OwnerOf("maizuru")}");
        return battles;
    }

    // A and B (destroyers, A the nearer) together at even odds; C, a cruiser group farther: A and B converge exactly as before, and C sails at
    // the landing besides them on its own (a chase, no converge of its), joining when it arrives. Off: A and B, C keeps its work.
    public static void TheCruiserGroupComesBesidesTheClosest() => Run(() =>
    {
        var before = new List<string>();
        foreach (bool rule in new[] { false, true })
        {
            Commander.StrongGroupToo = rule;
            var (s, c3, _) = StrongScene(300);
            CampaignSim sim = s.Sim;
            Assert.True(GeoPoint.DistanceNm(s.A.Position, s.Red.Position) < GeoPoint.DistanceNm(s.B.Position, s.Red.Position)
                        && GeoPoint.DistanceNm(s.B.Position, s.Red.Position) < GeoPoint.DistanceNm(c3.Position, s.Red.Position), $"(A nearest, C farthest: {StrongFigures(s, c3)})");
            int from = sim.State.Messages.Count;
            sim.AI.CommandNow();
            TimedAttack a = Attack(s);
            string said = string.Join(" | ", sim.State.Messages.Skip(from).Where(m => m.SideId == "blue" && m.Text.StartsWith("Sea of Japan (")).Select(m => m.Text));
            Console.WriteLine($"STRONG rule {(rule ? "on" : "off")}: {StrongFigures(s, c3)}; went {string.Join(" + ", AtTheLanding(s, c3))}; arms {Arms(s, a)}; C's Doing \"{s.Tree.NodeOf(c3.Id)?.Doing}\" || {said}");
            Assert.True(a != null && a.ArmIds.Count == 2 && a.ArmIds.Contains(s.A.Id) && a.ArmIds.Contains(s.B.Id), $"A and B converge as before ({Arms(s, a)}; {Tasks(sim)})");
            Assert.True(Reinforcing(s, c3) == rule, $"C {(rule ? "sails besides them" : "keeps its work")} ({Tasks(sim)})");
            if (rule)
            {
                Assert.True(s.Tree.NodeOf(c3.Id).Doing == "reinforcing Maizuru against the landing", s.Tree.NodeOf(c3.Id).Doing);
                Assert.True(Lines(sim).Count(t => t.EndsWith("): reinforcing Maizuru against the landing.")) == 1, string.Join(" | ", Lines(sim)));
            }
            List<string> battles = Battles(s, c3, 36);
            Console.WriteLine($"STRONG rule {(rule ? "on" : "off")}, the battles: {string.Join("; ", battles)}");
            Assert.True(battles.Count > 1 && battles[0].Contains("A + B"), $"A and B in the first battle together ({string.Join("; ", battles)})");
            before.Add(Arms(s, a));
        }
        Assert.True(before[0] == before[1], $"the closest the same ({string.Join(" / ", before)})");
    });

    // A, the nearest, at even odds alone; C a cruiser group farther: A guards Maizuru at once as before, and C goes to Maizuru's guard point
    // beside it (where the closest are, never at the landing alone); then the landing sails in: no battle with C alone.
    // Off: A alone.
    public static void TheNearestGuardsAtOnceTheCruiserGuardsBesideIt() => Run(() =>
    {
        foreach (bool rule in new[] { false, true })
        {
            Commander.StrongGroupToo = rule;
            var (s, c3, task) = StrongScene(300, aAlone: true);
            s.Sim.AI.CommandNow();
            CommandNode cn = s.Tree.NodeOf(c3.Id);
            bool guards = cn.Work?.Kind == MissionKind.GuardBase && cn.Work.BaseId == "maizuru" && cn.Job == $"guard:maizuru:landing:{s.Red.Id}";
            Console.WriteLine($"STRONGTOO rule {(rule ? "on" : "off")}: {StrongFigures(s, c3)}; went {string.Join(" + ", AtTheLanding(s, c3))}; arms {Arms(s, Attack(s))}; C's Doing \"{cn.Doing}\", "
                              + $"its place {(cn.Work?.Point is GeoPoint p ? $"{GeoPoint.DistanceNm(p, At(s.Sim, "maizuru")):0} nm off Maizuru" : "none")}");
            Assert.True(s.Tree.NodeOf(s.A.Id).Job == "guard:maizuru" && Attack(s) == null, $"A guards at once, no converge ({StrongFigures(s, c3)})");
            Assert.True(guards == rule && !Reinforcing(s, c3), $"C {(rule ? "guards Maizuru beside A" : "keeps its work")} ({StrongFigures(s, c3)}; {cn.Job})");
            if (rule)
                Assert.True(cn.Doing == "reinforcing Maizuru against the landing", cn.Doing);
            Assert.True(!AtTheLanding(s, c3).Contains("B"), "B keeps its work");
            // (Then the landing sails for Maizuru: the battles as it comes.)
            task.NotBefore = default;
            List<string> battles = Battles(s, c3, 24);
            Console.WriteLine($"STRONGTOO rule {(rule ? "on" : "off")}, the battles as the landing comes: {string.Join("; ", battles)}; C's job at the end {s.Tree.NodeOf(c3.Id)?.Job ?? "none"}, "
                              + $"Doing \"{s.Tree.NodeOf(c3.Id)?.Doing}\"");
            if (rule)
            {
                Assert.True(!battles.Any(x => x.Contains("[C]")), $"no battle with C alone ({string.Join("; ", battles)})");
                Assert.True(!(battles.FirstOrDefault(x => x.Contains("C") && x.Contains(" h [")) is string first) || first.Contains("A"), $"C's first battle beside A ({string.Join("; ", battles)})");
            }
        }
    });

    // The closest chasing it (A's chase of the landing) and red too strong for A and C together: C is not
    // sent. (Its proof the other way: TheCruiserGroupComesBesidesTheClosest, at even odds, sends it.)
    public static void BelowEvenWithTheChaseTheCruiserIsNotSent() => Run(() =>
    {
        var (s, c3, _) = StrongScene(300);
        CampaignSim sim = s.Sim;
        Commander c = sim.AI.Commander;
        foreach (TaskForce more in sim.State.TaskForces.Where(t => t.SideId == "red" && t != s.Red && t.Ships.Count > 0).ToList())
        {
            if (!CommandRules.Accepts(Stance.Hold, c.Strength(s.A) + c.Strength(s.B) + c.Strength(c3), c.Strength(s.Red)))
                break;
            s.Red.Ships.AddRange(more.Ships.Where(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
            more.Ships.RemoveAll(h => !sim.Catalog.IsSubmarine(h.UnitIni));
        }
        Assert.True(!CommandRules.Accepts(Stance.Hold, c.Strength(s.A) + c.Strength(c3), c.Strength(s.Red)), $"(below even, A and C: {StrongFigures(s, c3)})");
        sim.State.Command.Memory ??= new SideAiState { SideId = "blue" };
        s.Ai.Tasks.Add(new InterceptTask { MoverId = s.A.Id, TargetId = s.Red.Id, Why = "intercepting the enemy" });
        sim.AI.CommandNow();
        Console.WriteLine($"STRONGCHASEWEAK: {StrongFigures(s, c3)}; {Tasks(sim)}");
        Assert.True(!Reinforcing(s, c3) && !AtTheLanding(s, c3).Contains("C"), $"C not sent ({Tasks(sim)})");
    });

    // The closest (A, B and D, destroyers) below even together; C a cruiser group that with A is at even odds: the converge forms with C first
    // and A beside it, timed to one battle; B and D keep their work. Off: nobody goes in (a shadow at most).
    public static void TheCruiserNeededForTheOddsGoesTogether() => Run(() =>
    {
        foreach (bool rule in new[] { false, true })
        {
            Commander.StrongGroupToo = rule;
            var (s, c3, _, d) = StrongScene4(300, needed: true);
            s.Sim.AI.CommandNow();
            TimedAttack a = Attack(s);
            Console.WriteLine($"STRONGNEED rule {(rule ? "on" : "off")}: {StrongFigures(s, c3)}, D {d.Name} {s.Sim.AI.Commander.Strength(d):0} at {GeoPoint.DistanceNm(d.Position, s.Red.Position):0} nm; "
                              + $"went {string.Join(" + ", AtTheLanding(s, c3, d))}; arms {Arms(s, a)}; {Tasks(s.Sim)}");
            if (!rule)
            {
                Assert.True(a == null && AtTheLanding(s, c3, d).Count == 0, $"rule off: nobody goes in ({Tasks(s.Sim)})");
                continue;
            }
            Assert.True(a != null && a.ArmIds.Count == 2 && a.ArmIds[0] == c3.Id && a.ArmIds.Contains(s.A.Id), $"C and A, one converge ({Arms(s, a)})");
            Assert.True(!AtTheLanding(s, c3, d).Contains("B") && !AtTheLanding(s, c3, d).Contains("D"), "B and D keep their work");
            List<string> battles = Battles(s, c3, 36, d);
            Console.WriteLine($"STRONGNEED the battles: {string.Join("; ", battles)}");
            Assert.True(battles.Count > 1 && battles[0].Contains("A") && battles[0].Contains("C"), $"together in the first battle ({string.Join("; ", battles)})");
        }
    });

    // No battleship or cruiser group in reach, C the strongest by rating (destroyers): everything as before this rule, C not picked.
    public static void NoCruiserInReachAllAsBefore() => Run(() =>
    {
        var seen = new List<string>();
        foreach (bool rule in new[] { false, true })
        {
            Commander.StrongGroupToo = rule;
            var (s, c3, _) = StrongScene(300, cruiser: false);
            s.Sim.AI.CommandNow();
            string what = $"{string.Join(" + ", AtTheLanding(s, c3))}; arms {Arms(s, Attack(s))}; {string.Join(", ", new[] { s.A, s.B, c3 }.Select(g => $"{s.Tree.NodeOf(g.Id)?.Job}/{s.Ai.TaskOf(g.Id)?.Describe(s.Sim.State)}"))}";
            Console.WriteLine($"STRONGNONE rule {(rule ? "on" : "off")}: {StrongFigures(s, c3)}; {what}");
            Assert.True(!Reinforcing(s, c3), $"C, the strongest by rating but no cruiser, not sent ({what})");
            seen.Add(what);
        }
        Assert.True(seen[0] == seen[1], $"as before ({string.Join(" / ", seen)})");
    });

    // C a cruiser group nearest and at even odds alone: it guards Maizuru as before; nothing added (it is the strong group); on and off alike.
    public static void TheCruiserNearestAndEnoughGoesAlone() => Run(() =>
    {
        var seen = new List<string>();
        foreach (bool rule in new[] { false, true })
        {
            Commander.StrongGroupToo = rule;
            var (s, c3, _) = StrongScene(150, cAlone: true);
            Assert.True(GeoPoint.DistanceNm(c3.Position, s.Red.Position) < GeoPoint.DistanceNm(s.A.Position, s.Red.Position), $"(C nearest: {StrongFigures(s, c3)})");
            s.Sim.AI.CommandNow();
            List<string> went = AtTheLanding(s, c3);
            Console.WriteLine($"STRONGNEAR rule {(rule ? "on" : "off")}: {StrongFigures(s, c3)}; went {string.Join(" + ", went)}");
            Assert.True(s.Tree.NodeOf(c3.Id)?.Job == "guard:maizuru" && !Reinforcing(s, c3), $"C guards Maizuru ({Tasks(s.Sim)})");
            seen.Add($"{string.Join("+", went)} {string.Join(",", new[] { s.A, s.B, c3 }.Select(g => s.Tree.NodeOf(g.Id)?.Job))}");
        }
        Assert.True(seen[0] == seen[1], $"as before ({string.Join(" / ", seen)})");
    });

    // The landing holding off Maizuru, A and B some 160 and 175 nm off it (in time), C the cruiser group just beyond the 4 h it has left:
    // C is not sent (B3's "only groups in time"), A and B go. "Only in time" off: C is sent besides them.
    public static void AStrongGroupOutOfTimeIsNotSent() => Run(() =>
    {
        foreach (bool inTime in new[] { true, false })
        {
            Commander.OnlyInTime = inTime;
            var (s, c3, task) = StrongScene(300);
            CampaignSim sim = s.Sim;
            HoldOff(sim, s.Red, task);
            Rhythm rhythm = sim.AI.Rhythm;
            GeoPoint Near(TaskForce g, double nm, double from) => Enumerable.Range(0, 72).Select(i => GeoPoint.Offset(s.Red.Position, from + i * 5, nm))
                .First(p => sim.Nav.IsOpenWater(p, NavGrid.OpenWaterDepthM) && sim.Nav.FindPath(p, s.Red.Position) != null);
            Put(sim, s.A, Near(s.A, 160, 0));
            Put(sim, s.B, Near(s.B, 175, 40));
            // (B under the Sea of Japan too: the landing's new place puts a base of B's own sector under threat, whose guard it would be.)
            s.Tree.AssignToSector(sim.State, s.B.Id, s.Region.SectorId);
            s.Tree.Sync(sim.State);
            s.Tree.NodeOf(s.B.Id).ReassignedAt = default;
            double toGo = Invasions.HoursToGo(task.HoldSince.Value, sim.State.Now);
            // (C as near as it can be and still close only after the base falls: out 25 nm at a time.)
            for (double nm = 250; nm <= 1000; nm += 25)
            {
                Put(sim, c3, Near(c3, nm, 240));
                if (rhythm.ClosingHours(c3, s.Red) > toGo + 0.25)
                    break;
            }
            string closing = $"A {rhythm.ClosingHours(s.A, s.Red):0.0} h, B {rhythm.ClosingHours(s.B, s.Red):0.0} h, C {rhythm.ClosingHours(c3, s.Red):0.0} h to close, {toGo:0.0} h to go";
            Assert.True(rhythm.ClosingHours(s.A, s.Red) <= toGo && rhythm.ClosingHours(s.B, s.Red) <= toGo && rhythm.ClosingHours(c3, s.Red) > toGo, $"(A and B in time, C not: {closing})");
            sim.State.Now = sim.State.Now.AddMinutes(1);
            sim.AI.CommandNow();
            List<string> went = AtTheLanding(s, c3);
            Console.WriteLine($"STRONGLATE in time {(inTime ? "on" : "off")}: {StrongFigures(s, c3)}; {closing}; went {string.Join(" + ", went)}; {Tasks(sim)}");
            if (inTime)
                Assert.True(!went.Contains("C") && went.Contains("A") && went.Contains("B"), $"C not sent, A and B go ({string.Join(" + ", went)}; {Tasks(sim)})");
            else
                Assert.True(went.Contains("C"), $"(in time off: C sent: {string.Join(" + ", went)}; {Tasks(sim)})");
        }
    });

    // Red made too strong for A, B and C together: nobody goes in (no arm, no guard, no chase of C); a shadow or nothing.
    public static void BelowEvenWithTheStrongGroupNobodyGoesIn() => Run(() =>
    {
        var (s, c3, _) = StrongScene(300);
        CampaignSim sim = s.Sim;
        Commander c = sim.AI.Commander;
        foreach (TaskForce more in sim.State.TaskForces.Where(t => t.SideId == "red" && t != s.Red && t.Ships.Count > 0).ToList())
        {
            if (CommandRules.Accepts(Stance.Hold, c.Strength(s.A) + c.Strength(s.B) + c.Strength(c3), c.Strength(s.Red)) == false)
                break;
            s.Red.Ships.AddRange(more.Ships.Where(h => !sim.Catalog.IsSubmarine(h.UnitIni)));
            more.Ships.RemoveAll(h => !sim.Catalog.IsSubmarine(h.UnitIni));
        }
        Assert.True(!CommandRules.Accepts(Stance.Hold, c.Strength(s.A) + c.Strength(s.B) + c.Strength(c3), c.Strength(s.Red)), $"(below even all together: {StrongFigures(s, c3)})");
        sim.AI.CommandNow();
        List<string> went = AtTheLanding(s, c3);
        Console.WriteLine($"STRONGWEAK: {StrongFigures(s, c3)}; went {string.Join(" + ", went)}; {Tasks(sim)} || {string.Join(" | ", Lines(sim))}");
        Assert.True(went.Count == 0 && Attack(s) == null && !Reinforcing(s, c3), $"nobody goes in ({Tasks(sim)})");
        // (A shadow is no group sent in and no base flies here (his bases are on direct control in this scene):
        // "nothing able to defend Maizuru.", not "reinforcing".)
        Assert.True(Lines(sim).Count == 1 && Lines(sim)[0].EndsWith("): nothing able to defend Maizuru."), string.Join(" | ", Lines(sim)));
        SideMessage line = sim.State.Messages.First(m => m.Text == Lines(sim)[0]);
        Assert.True(line.Level == MessageLevel.Routine && line.Stop == FastForwardStop.None && line.Where is GeoPoint p && GeoPoint.DistanceNm(p, At(sim, "maizuru")) < 1,
                    "routine, no stop, at Maizuru");
    });

    // (Printed) The groups on the three real maps at their start that could be a strong group: holding a battleship or a
    // cruiser (UnitCategories.OfShip), no carrier or helicopter cruiser (Commander.HasCarrier: kept safe), not all submarines; per side.
    public static void StrongGroupsOnTheRealMaps()
    {
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" })
        {
            CampaignDefinition d = CampaignDefinition.Load(TestPaths.Campaign(id));
            IUnitCatalog catalog = RatingsTests.CatalogOf(d.start.Year < 1980 ? 1972 : 1985);
            CampaignState state = StateFactory.Create(d, catalog, new StartOptions { PlayerSideId = d.sides[0].id });
            foreach (SideDefinition side in d.sides)
            {
                bool Big(Hull h) => UnitCategories.OfShip(h.UnitIni, catalog.Ship(h.UnitIni)?.TypeAbbr, d.replenishment.ContainsKey(h.UnitIni)) is "Battleships" or "Cruisers";
                List<string> groups = state.TaskForces.Where(t => t.SideId == side.id && t.Convoy == null && t.Ships.Any(Big) && !Commander.HasCarrier(catalog, t) && !t.Ships.All(h => catalog.IsSubmarine(h.UnitIni)))
                    .OrderBy(t => t.Name, StringComparer.Ordinal)
                    .Select(t => $"{t.Name} ({string.Join(", ", t.Ships.Where(Big).Select(h => h.UnitIni).Distinct())})").ToList();
                int withDeck = state.TaskForces.Count(t => t.SideId == side.id && t.Convoy == null && t.Ships.Any(Big) && Commander.HasCarrier(catalog, t));
                Console.WriteLine($"STRONGREAL {id} {side.id}: {groups.Count} group(s): {string.Join("; ", groups)} | left out as deck groups: {withDeck}");
            }
        }
    }

    // ((1.0.5, B6 step 0) The strong guard's tasker) C, made a battleship (45,000 t: kept safe by A4), guards Maizuru beside A: its job is
    // tasked by Maizuru's sector, so A4's kept-safe rules read it as a sector's job ("on a mission of his own" with the old tasker 0). A held
    // submarine contact put on its way: the next round it is let go of the guard, why said (A4's way check), and does not sail through; with
    // the old tasker 0 it keeps the guard and sails on.
    public static void TheStrongGuardKeepsClearOnItsWay() => Run(() =>
    {
        try
        {
            FixedCatalog.EditShip = spec =>
            {
                if (spec.IniName == "usn_bb_iowa")
                    spec.DisplacementT = 45000;
            };
            var seen = new List<string>();
            foreach (bool sectors in new[] { true, false })
            {
                var (s, c3, _) = StrongScene(300, aAlone: true);
                CampaignSim sim = s.Sim;
                c3.Ships.First(h => UnitCategories.OfShip(h.UnitIni, sim.Catalog.Ship(h.UnitIni)?.TypeAbbr, false) is "Battleships" or "Cruisers").UnitIni = "usn_bb_iowa";
                sim.AI.CommandNow();
                CommandNode cn = s.Tree.NodeOf(c3.Id);
                CommandNode maizuruSector = s.Tree.SectorNode(sim.State.Sectors.SectorAt(At(sim, "maizuru")));
                Assert.True(cn.Job == $"guard:maizuru:landing:{s.Red.Id}" && cn.TaskedBy == maizuruSector.Id, $"C guards beside A, tasked by Maizuru's sector ({cn.Job}, {cn.TaskedBy})");
                Assert.True(sim.AI.PlayerCommander.KeptSafeWhyNot(cn, c3) == null, $"C kept safe ({sim.AI.PlayerCommander.KeptSafeWhyNot(cn, c3)})");
                if (!sectors)
                {
                    // (The old tasker, 73cb4056.)
                    cn.TaskedBy = 0;
                    Assert.True(sim.AI.PlayerCommander.KeptSafeWhyNot(cn, c3) == "on a mission of his own", "(the old tasker: not kept safe)");
                }
                Assert.True(c3.Route.Count > 0, "(C on its way to Maizuru's guard point)");
                TaskForce boat = sim.State.TaskForces.First(t => t.SideId == "red" && t.Ships.Count > 0 && t.Ships.All(h => sim.Catalog.IsSubmarine(h.UnitIni)));
                GeoPoint on = c3.Route[Math.Min(c3.Route.Count - 1, c3.Route.Count / 2)].Point;
                Put(sim, boat, on);
                sim.State.IntelOf("blue").Contacts[boat.Id] = new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = boat.Position, LastSeen = sim.State.Now, Count = 2, SideId = "red" };
                int from = sim.State.Messages.Count;
                sim.State.Now = sim.State.Now.AddMinutes(30);
                sim.AI.CommandNow();
                string said = string.Join(" | ", sim.State.Messages.Skip(from).Where(m => m.SideId == "blue" && m.Text.StartsWith(c3.Name + " (")).Select(m => m.Text));
                bool through = c3.Route.Any(p => GeoPoint.DistanceNm(p.Point, boat.Position) < 5);
                string what = $"job {cn.Job ?? "none"}, Doing \"{cn.Doing}\", route through the boat {through} || {said}";
                Console.WriteLine($"STRONGCLEAR {(sectors ? "sector's tasker" : "old tasker 0")}: {what}");
                if (sectors)
                    Assert.True(cn.Job != $"guard:maizuru:landing:{s.Red.Id}" && !through && said.Contains("submarine"), $"let go of the guard, why said, not through the boat ({what})");
                else
                    Assert.True(cn.Job == $"guard:maizuru:landing:{s.Red.Id}", $"the old tasker: keeps the guard ({what})");
                seen.Add(what);
            }
        }
        finally
        {
            FixedCatalog.EditShip = null;
        }
    });

    // ((1.0.5, B6 step 0) The strong guard released by the normal path) C guards Maizuru beside A; the landing turns away (its task gone): the
    // next round C is let go by CommandTree.Release before the sectors' round and its sector gives it work in that same round.
    public static void TheStrongGuardIsReleasedAndTakesWorkAtOnce() => Run(() =>
    {
        var (s, c3, task) = StrongScene(300, aAlone: true);
        CampaignSim sim = s.Sim;
        sim.AI.CommandNow();
        CommandNode cn = s.Tree.NodeOf(c3.Id);
        Assert.True(cn.Job == $"guard:maizuru:landing:{s.Red.Id}", $"(C guards beside A: {cn.Job})");
        BaseDefenceTests.Red(sim).Tasks.Remove(task);
        sim.State.Now = sim.State.Now.AddMinutes(30);
        sim.AI.CommandNow();
        Console.WriteLine($"STRONGRELEASE: C's job {cn.Job ?? "none"}, tasked by {cn.TaskedBy}, work {cn.Work?.Kind.ToString() ?? "none"}, Doing \"{cn.Doing}\"");
        Assert.True(cn.Job != null && !Commander.StrongGuard(cn.Job) && cn.TaskedBy != 0 && cn.Work != null, $"let go and its sector's work the same round ({cn.Job}, {cn.Doing})");
    });

    // A save after C was sent besides A and B: read back, the next round does on the loaded game exactly what it does on the one kept.
    public static void SaveAndLoadWithTheStrongGroupChangesNothing() => Run(() =>
    {
        var (s, c3, _) = StrongScene(300);
        s.Sim.AI.CommandNow();
        Assert.True(Reinforcing(s, c3), $"(C sent: {Tasks(s.Sim)})");
        CampaignSim again = Reloaded(s.Sim);
        foreach (CampaignSim sim in new[] { s.Sim, again })
        {
            sim.State.Now = sim.State.Now.AddMinutes(30);
            sim.AI.CommandNow();
        }
        string Of(CampaignSim sim) => $"{Tasks(sim)} || {string.Join(" | ", sim.State.Messages.Where(m => m.SideId == "blue").Select(m => m.Text).TakeLast(8))}";
        Console.WriteLine($"STRONGSAVE kept: {Of(s.Sim)}");
        Console.WriteLine($"STRONGSAVE loaded: {Of(again)}");
        Assert.True(Of(s.Sim) == Of(again), "the same next round");
    });

    private static CampaignSim Reloaded(CampaignSim sim)
    {
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "B2", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"read ({refused})");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        var again = new CampaignSim(loaded, TestWorld.Nav, sim.Catalog);
        again.Weather.Sample = (p, utc) => default;
        again.State.Sectors ??= SectorMap.For(Pacific);
        again.State.Command.Sync(again.State);
        return again;
    }
}
