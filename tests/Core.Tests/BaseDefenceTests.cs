using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// Bases fight (0.22; bases were passive before): coastal units in the battle; garrison size based on the amount of supplies;
// 0-4 anti-ship batteries by stock %, with ground troops and an anti-air missile defence beside them; batteries destroyed in
// combat do not deplete stocks; the contact with the base made 50 nm away with the landing force; after the battle the landing
// force still needs to approach within 20 nm to take the port; the ground troops join at 50 nm as well; stronger defences for
// red depot ports.
internal static class BaseDefenceTests
{
    // The test world with each nation's anti-ship batteries, SAM sites and troops, landing ships' lift (ARG Tarawa: 3 + 2 + 1
    // battalions), Longtian Fuzhou's airfield; nothing at sea.
    internal static CampaignSim World()
    {
        CampaignSim sim = TestWorld.NewSim(campaign =>
        {
            campaign.ground.garrisons["US"] = new List<string> { "usa_spa_m110a1", "usa_spa_m109a2" };
            campaign.ground.garrisons["China"] = new List<string> { "pla_hy-2_launcher", "pla_hy-1_launcher" };
            campaign.ground.garrisons["Soviet"] = new List<string> { "wp_asc_rubezh", "wp_asc_redut" };
            campaign.ground.airDefence["US"] = new List<string> { "usa_sam_site_nike_hercules" };
            campaign.ground.airDefence["China"] = new List<string> { "wp_sam_site_sa-2" };
            campaign.ground.airDefence["Soviet"] = new List<string> { "wp_sam_site_sa-3", "wp_sa-8_launcher" };
            campaign.ground.troops["US"] = new List<string> { "usa_mbt_m60", "usa_aaa_vulcan", "usa_apc_m113" };
            campaign.ground.troops["China"] = new List<string> { "pla_lt_type_63", "pla_aaa_type65", "pla_apc_type63" };
            campaign.ground.troops["Soviet"] = new List<string> { "wp_mbt_t-72a", "wp_zsu-57", "wp_lt_pt-76" };
            campaign.ground.garrisonSize["Depot:red"] = new GarrisonSize { airDefence = 3, troops = 5 };
            campaign.ground.lift["usn_lha_tarawa"] = 3;
            campaign.ground.lift["usn_lpd_austin"] = 2;
            campaign.ground.lift["usn_lst_newport"] = 1;
            // (Red's Amphibious Group 2 + 2 + 2: the AI's six; 0.22, every AI landing needs them.)
            campaign.ground.lift["wp_bdk_ivan_rogov"] = 2;
            campaign.ground.lift["wp_bdk_ropucha"] = 2;
            // (Longtian Fuzhou's airfield, next to it: one place.)
            campaign.bases.First(b => b.id == "longtian").port = "fuzhou";
        });
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        return sim;
    }

    // The red AI's memory (made by its first plan otherwise).
    internal static SideAiState Red(CampaignSim sim)
    {
        if (!sim.State.AiSides.TryGetValue("red", out SideAiState ai))
            sim.State.AiSides["red"] = ai = new SideAiState { SideId = "red" };
        return ai;
    }

    // A base's place (it and the airfield or port next to it) stocked to `share` of what it should hold.
    internal static void Stock(CampaignSim sim, string baseId, double share)
    {
        foreach (BaseDefinition b in sim.Invasions.Place(sim.State.Definition.Base(baseId)))
        {
            BaseStock stock = sim.State.StockOf(b.id), target = sim.State.TargetOf(b.id);
            stock.Clear();
            stock.Add(target, share);
        }
        // (A place's batteries are stored by its stock level at the war's start, so a test's starting stocks store it again.)
        Reseed(sim, baseId);
    }

    // A place's automatic set stored again, as the war's first day would with its stocks now.
    internal static void Reseed(CampaignSim sim, string baseId)
    {
        sim.State.Defenders.Remove(sim.Invasions.PlaceKey(sim.State.Definition.Base(baseId)));
        Invasions.SeedPlace(sim.State, sim.State.Definition.Base(baseId));
    }

    // Off a base, at sea (its port's way out).
    internal static void Off(CampaignSim sim, TaskForce taskForce, string baseId)
    {
        if (!taskForce.AtSea)
            sim.Orders.Sortie(taskForce);
        sim.Nav.TrySnapToSea(sim.State.Position(sim.State.Definition.Base(baseId)), out GeoPoint sea);
        taskForce.Position = sea;
        taskForce.Route.Clear();
    }

    // A group `nm` from a base, at sea, on the first bearing that has water there.
    internal static void Out(CampaignSim sim, TaskForce taskForce, string baseId, double nm)
    {
        if (!taskForce.AtSea)
            sim.Orders.Sortie(taskForce);
        GeoPoint at = sim.State.Position(sim.State.Definition.Base(baseId));
        taskForce.Position = Enumerable.Range(0, 36).Select(k => GeoPoint.Offset(at, 180 + k * 10, nm)).First(p => sim.Nav.IsNavigable(p));
        taskForce.Route.Clear();
    }

    // 0 to 4 anti-ship batteries, one for each quarter of the base's stock level; its SAM sites and troops by its kind
    // whatever its stocks (a naval base 2 and 3, a port 1 and 2); a red depot more (3 and 5); none for a base nobody holds.
    public static void TheGarrisonIsBatteriesByStockAndAFixedDefence()
    {
        CampaignSim sim = World();
        BaseDefinition sasebo = sim.State.Definition.Base("sasebo");
        Stock(sim, "sasebo", 1);
        List<string> full = sim.Invasions.DefendersOf(sasebo);
        Assert.True(sim.Invasions.Batteries(sasebo) == 4 && sim.Invasions.BatteriesOf(sasebo).SequenceEqual(new[] { "usa_spa_m110a1", "usa_spa_m109a2", "usa_spa_m110a1", "usa_spa_m109a2" }),
                    "a full base: four anti-ship batteries");
        Assert.True(full.Count == 9 && full.Count(u => u == "usa_sam_site_nike_hercules") == 2 && full.Contains("usa_mbt_m60") && full.Contains("usa_aaa_vulcan"),
                    $"and its fixed garrison, 2 SAM sites and 3 ground units ({string.Join(", ", full)})");
        Stock(sim, "sasebo", 0.6);
        Assert.True(sim.Invasions.Batteries(sasebo) == 2 && sim.Invasions.DefendersOf(sasebo).Count == 7, "at 60 %: two batteries, the same garrison");
        Stock(sim, "sasebo", 0.2);
        Assert.True(sim.Invasions.Batteries(sasebo) == 0 && sim.Invasions.DefendersOf(sasebo).Count == 5, "under a quarter: no battery, the garrison still there");
        Assert.True(sim.Invasions.GarrisonOf(sim.State.Definition.Base("fuzhou")) == (1, 2), "a port: 1 SAM site and 2 ground units");
        BaseDefinition vladivostok = sim.State.Definition.Base("vladivostok");
        vladivostok.depot = true;
        Assert.True(sim.State.IsDepot(vladivostok) && sim.Invasions.GarrisonOf(vladivostok) == (3, 5), "a red depot: 3 SAM sites and 5 ground units");
        Assert.True(sim.Invasions.GarrisonOf(sim.State.Definition.Base("yokosuka")) == (2, 3), "a blue one as any naval base");
        sim.State.BaseOwner["sasebo"] = null;
        Assert.True(sim.Invasions.DefendersOf(sasebo).Count == 0, "a base nobody holds: none");
    }

    // A battle near a base has its land units ashore, in battle and auto-resolved alike; troops can't hit ships. Those
    // destroyed are the battle's losses only (batteries destroyed in combat do not deplete stocks).
    public static void TheGarrisonFightsAndItsLossesLeaveTheStock()
    {
        CampaignSim sim = World();
        Stock(sim, "zhoushan", 1);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        Off(sim, desron, "zhoushan");
        var engagement = new Engagement { Id = 993, Point = desron.Position, PlayerSideId = "blue", EnemySideId = "red" };
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { desron } });
        List<BattleUnit> land = plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.BaseId == "zhoushan").ToList();
        Assert.True(land.Count == 9 && land[0].UnitIni == "pla_hy-2_launcher" && land.All(u => u.SideId == "red"), $"its 4 batteries, 2 SAM sites and 3 ground units ({land.Count})");
        Assert.True(land.All(u => !sim.Nav.IsWater(u.Position)), "each on land");
        Assert.True(Invasions.LandRating("pla_lt_type_63") == (0, 0) && Invasions.LandRating("wp_sam_site_sa-2").Aaw > 0, "troops fire at nothing at sea; SAM sites at aircraft");
        AutoResolve.Outcome outcome = AutoResolve.Resolve(plan, sim.Catalog, 17);
        Assert.True(land.Any(u => outcome.Fired.ContainsKey(u.Tag) || outcome.Destroyed.Contains(u.Tag)), "auto-resolve fights them");
        BaseDefinition zhoushan = sim.State.Definition.Base("zhoushan");
        double fuel = sim.State.StockOf("zhoushan").ShipFuelT;
        sim.Battles.Apply(plan, new HashSet<string> { land[0].Tag }, 1);
        Assert.True(sim.State.StockOf("zhoushan").ShipFuelT == fuel && sim.Invasions.Batteries(zhoushan) == 4, "its stock untouched, four batteries still");
    }

    // An enemy landing group making for our base, within 50 nm of it: a contact (an alert, the clock stops), before its hold;
    // our ready ships in port sortie into it (not one under repair), the landing starts where it is, the base's land units
    // stand at the base. Left to the garrison, the defence fights it out; the battle takes nothing; the ships that sortied go
    // back in.
    public static void AnEnemyLandingWithin50NmMeetsTheBase()
    {
        CampaignSim sim = World();
        Stock(sim, "sasebo", 1);
        TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        Out(sim, landing, "sasebo", 40);
        var task = new InvasionTask { MoverId = landing.Id, BaseId = "sasebo", Opening = true };
        Red(sim).Tasks.Add(task);
        List<TaskForce> ready = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.PortId == "sasebo").ToList();
        TaskForce repairing = sim.State.TaskForces.First(t => t.Name == "Escort Flotilla 3");
        repairing.PortId = "sasebo";
        repairing.Ships[0].Damage = 0.3;
        Assert.True(ready.Count > 0, "(our ships in port at Sasebo)");
        for (int step = 0; step < 5 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement engagement = sim.State.PendingEngagement;
        Assert.True(engagement?.Landing?.Approach == true && engagement.Landing.BaseId == "sasebo" && engagement.Landing.TaskForceId == landing.Id, "the approach's contact");
        Assert.True(task.HoldSince == null, "before the landing holds (still beyond 20 nm)");
        Assert.True(sim.ClockStopped && sim.State.Messages.Any(m => m.SideId == "blue" && m.Level == MessageLevel.Alert && m.Text.Contains("off Sasebo")), "an alert, the clock stopped");
        Assert.True(ready.All(t => t.AtSea && engagement.Contacts.Contains(t) && engagement.Landing.Sortied.Contains(t.Id)), "our ready ships sortied into the contact");
        Assert.True(!repairing.AtSea && !engagement.Landing.Sortied.Contains(repairing.Id), "not a group under repair");

        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment());
        Assert.True(plan.Units.Count(u => u.Kind == BattleUnitKind.Land && u.BaseId == "sasebo") == 9, "the base's land units in it");
        BattleUnit lead = plan.Units.First(u => u.TaskForce == landing);
        Assert.True(GeoPoint.DistanceNm(lead.Position, landing.Position) < 1.5, "the landing starts where it is");
        sim.Invasions.LeaveToGarrison(engagement);
        BattleReport report = sim.State.Reports.Last();
        Assert.True(sim.State.PendingEngagement == null && report.EngagementId == engagement.Id && report.Landing != null && report.Landing.Contains("Sasebo"),
                    $"fought out, the report says how the landing stands ({report.Landing})");
        Assert.True(sim.State.OwnerOf("sasebo") == "blue", "the battle takes nothing");
        // (0.22: while the landing still comes, they stay at sea off the port; else back in.)
        // ((0.26, auto-resolve step 6) Whether it still comes is Invasions' own call (StillComing: a landing that lost too much of its lift
        // to assault is turned away, which damage by chance makes likelier): the groups either all stay, defending, or all go back in.)
        List<TaskForce> afloat = ready.Where(t => sim.State.TaskForces.Contains(t)).ToList();
        bool coming = afloat.Any(t => sim.Invasions.Defends(t.Id));
        Assert.True(afloat.All(t => coming ? t.AtSea && sim.Invasions.Defends(t.Id) : t.DestinationPortId == "sasebo" || !t.AtSea),
                    coming ? "the ships that sortied stay off the port while the landing still comes" : "the ships that sortied go back in");
    }

    // (0.22: at the start of a port battle the ships in port never spawn on land) Our ships in port at
    // Sasebo sortie into the approach's contact at the port's egress, in open water (Orders.Egress: before, the nearest water
    // point, 0.7 nm in); a group "where it is" on a coastal water point starts the battle moved into open water nearby, off its
    // stations, every ship apart.
    public static void ShipsInPortStartTheBattleAfloat()
    {
        CampaignSim sim = World();
        TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        Out(sim, landing, "sasebo", 40);
        Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "sasebo", Opening = true });
        // (0.23.1) A second group of ours in port there too: groups sortied together start apart.
        TaskForce second = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.PortId != null && t.PortId != "sasebo" && !t.Ships.Any(s => sim.Catalog.IsSubmarine(s.UnitIni)));
        second.PortId = "sasebo";
        second.Position = sim.State.Position(sim.State.Definition.Base("sasebo"));
        List<TaskForce> ready = sim.State.TaskForces.Where(t => t.SideId == "blue" && t.PortId == "sasebo").ToList();
        Assert.True(ready.Count >= 2, "(our ships in port at Sasebo, two groups)");
        for (int step = 0; step < 5 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement engagement = sim.State.PendingEngagement;
        Assert.True(engagement?.Landing?.Approach == true, "(the approach's contact)");
        GeoPoint port = sim.State.Position(sim.State.Definition.Base("sasebo"));
        GeoPoint egress = Orders.Egress(sim.Nav, port).Value;
        Assert.True(sim.Nav.IsOpenWater(egress) && ready.All(t => t.AtSea && GeoPoint.DistanceNm(t.Position, egress) < 0.01), "sortied to the port's egress, in open water");
        Assert.True(sim.Nav.TrySnapToSea(port, out GeoPoint coast) && !sim.Nav.IsOpenWater(coast), "(the old egress, a coastal water point)");
        landing.Position = coast;

        // (0.23.1: our groups sortied from the port deployed too, as the player would; before, none were, and their check held for none.)
        var deployment = new Deployment();
        deployment.TaskForces.AddRange(ready);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        List<BattleUnit> ships = plan.Units.Where(u => u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine).ToList();
        foreach (BattleUnit ship in ships)
            Assert.True(sim.Nav.IsOpenWater(ship.Position, ship.Kind == BattleUnitKind.Submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM),
                        $"{ship.GroupName} {ship.UnitIni} starts in open water");
        List<BattleUnit> landed = ships.Where(u => u.TaskForce == landing).ToList();
        BattleUnit leader = landed.FirstOrDefault(u => u.ShipIndex == 0);
        Assert.True(leader != null && GeoPoint.DistanceNm(leader.Position, coast) is double nm && nm > 0.1 && nm <= Battles.AfloatSearchNm
                    && plan.ShipsMovedAfloat.Any(s => s.StartsWith($"{landing.Name}: the group")) && plan.ShipsNotAfloat.Count == 0,
                    $"the landing moved into open water nearby as a whole ({string.Join("; ", plan.ShipsMovedAfloat)})");
        // (R3: its formation kept, every escort still on its station round the leader.)
        foreach (BattleUnit escort in landed.Where(u => u.Station.HasValue && !u.OffStation))
            Assert.True(GeoPoint.DistanceNm(escort.Position, Formations.Place(leader.Position, leader.HeadingDeg, escort.Station.Value)) < 0.1, $"{escort.UnitIni} on its station");
        // (0.23.1: ships spawned on top of each other in port battles, every group sortied to the
        // egress started there, leader on leader) Every ship of the battle apart, ours from the port too: one group at the egress,
        // the others moved as a whole into open water near it.
        for (int i = 0; i < ships.Count; i++)
            for (int j = i + 1; j < ships.Count; j++)
                Assert.True(GeoPoint.DistanceNm(ships[i].Position, ships[j].Position) >= Battles.ShipSeparationNm - 1e-6,
                            $"{ships[i].GroupName} {ships[i].UnitIni} and {ships[j].GroupName} {ships[j].UnitIni} apart ({GeoPoint.DistanceNm(ships[i].Position, ships[j].Position):0.00} nm)");
        List<BattleUnit> leaders = ready.Select(t => plan.Units.FirstOrDefault(u => u.TaskForce == t && u.ShipIndex == 0)).Where(u => u != null).ToList();
        Assert.True(leaders.Count >= 2 && leaders.All(u => GeoPoint.DistanceNm(u.Position, egress) <= Battles.AfloatSearchNm) && leaders.Any(u => GeoPoint.DistanceNm(u.Position, egress) < 0.01),
                    $"our {leaders.Count} groups' leaders at or near the egress ({string.Join(", ", leaders.Select(u => $"{GeoPoint.DistanceNm(u.Position, egress):0.0} nm"))}; moved: {string.Join("; ", plan.ShipsMovedAfloat)})");
    }

    // (R3) Shanghai's egress is far out, past the Yangtze's shallows: a group leaving port sails that way out
    // first, held at the egress for its distance at the group's speed, then on along its course; not a free jump of 28 nm.
    public static void LeavingPortSailsTheWayOut()
    {
        CampaignSim sim = World();
        TaskForce group = sim.State.TaskForces.First(t => t.PortId == "shanghai");
        GeoPoint port = sim.State.Position(sim.State.Definition.Base("shanghai"));
        GeoPoint egress = Orders.Egress(sim.Nav, port, out double outNm).Value;
        Assert.True(outNm > 15, $"(Shanghai's egress far out: {outNm:0} nm)");
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = System.DateTime.MaxValue;
        Assert.True(sim.Orders.Sortie(group) == null && GeoPoint.DistanceNm(group.Position, egress) < 0.01, "at the egress");
        // ((Rework A) At its map speed, 6x its own: Movement.ShipMapFactor.)
        double hours = outNm / (group.SpeedKnots * Movement.ShipMapFactor);
        Assert.True(System.Math.Abs((group.LeavingPortUntil - sim.State.Now).TotalHours - hours) < 0.01, "held for the way out");
        Assert.True(sim.Orders.SetCourse(group, GeoPoint.Offset(egress, 90, 100), append: false) == null, "(a course out to sea)");
        sim.Advance(sim.State.Now.AddHours(hours * 0.9));
        Assert.True(GeoPoint.DistanceNm(group.Position, egress) < 0.01, "still on its way out");
        sim.Advance(group.LeavingPortUntil.AddHours(1 / Movement.ShipMapFactor));
        Assert.True(GeoPoint.DistanceNm(group.Position, egress) is double on && System.Math.Abs(on - group.SpeedKnots) < 1.5, $"then 10 min on along its course, its speed's miles ({GeoPoint.DistanceNm(group.Position, egress):0.0} nm)");
    }

    // Once an approach: no second contact while it stays within 60 nm, nor when it holds within 20 nm with the base's defences
    // ashore destroyed (an alert as its four hours start, and the hold takes the base); drawn off beyond 60 nm and back within
    // 50, a new contact.
    public static void OnceAnApproachThenTheHoldTakesIt()
    {
        CampaignSim sim = World();
        TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        Out(sim, landing, "sasebo", 40);
        Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "sasebo", Opening = true });
        for (int step = 0; step < 5 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement first = sim.State.PendingEngagement;
        Assert.True(first?.Landing?.Approach == true, "(the approach's contact)");
        sim.Invasions.SendBack(first.Landing);
        // (Its land units destroyed in that battle, as far as the hold goes: the player needs to destroy
        // all land units to start the base capture.)
        TestWorld.DestroyDefences(sim, "sasebo");
        for (int step = 0; step < 6 * 14 && sim.State.OwnerOf("sasebo") == "blue"; step++)
        {
            Assert.True(sim.State.PendingEngagement?.Landing?.Approach != true || sim.State.PendingEngagement == first, "no second contact for the same approach");
            sim.State.PendingEngagement = null;
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(sim.State.Messages.Count(m => m.SideId == "blue" && m.Level == MessageLevel.Alert && m.Text.Contains("holding off Sasebo")) == 1, "an alert as the four hours start");
        Assert.True(sim.State.OwnerOf("sasebo") == "red", "the hold takes it");

        CampaignSim again = World();
        TaskForce second = again.State.TaskForces.First(t => t.Name == "Amphibious Group");
        Out(again, second, "sasebo", 45);
        Red(again).Tasks.Add(new InvasionTask { MoverId = second.Id, BaseId = "sasebo", Opening = true, NotBefore = System.DateTime.MaxValue });
        again.Advance(again.State.Now.AddMinutes(1));
        Assert.True(again.State.PendingEngagement?.Landing?.Approach == true, "(a first contact)");
        again.Invasions.SendBack(again.State.PendingEngagement.Landing);
        again.State.PendingEngagement = null;
        Out(again, second, "sasebo", 70);
        again.Advance(again.State.Now.AddMinutes(1));
        again.State.PendingEngagement = null;
        Out(again, second, "sasebo", 45);
        again.Advance(again.State.Now.AddMinutes(1));
        Assert.True(again.State.PendingEngagement?.Landing?.Approach == true, "drawn off beyond 60 nm and back: a new contact");
    }

    // Our landing on an enemy port meets its defence within 50 nm: its boats in port sortie into the contact where they are,
    // its field's ready fighters take off in the battle, its and its airfield's land units stand ashore. Called off, the
    // landing is broken off and the boats go back in.
    public static void OurLandingMeetsTheEnemysDefence()
    {
        CampaignSim sim = World();
        Stock(sim, "fuzhou", 1);
        TaskForce arg = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        TaskForce boats = sim.State.TaskForces.First(t => t.Name == "Fujian Missile Boat Squadron");
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        Off(sim, arg, "fuzhou");
        // (Red's planning frozen: its boats wait in port, not sent out at us first.)
        sim.AI.Memory("red").NextPlan = sim.AI.Memory("red").NextReact = System.DateTime.MaxValue;
        Assert.True(sim.Missions.Invade(arg, fuzhou) == null, "invasion ordered");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement engagement = sim.State.PendingEngagement;
        Assert.True(engagement?.Landing?.Approach == true && engagement.EnemySideId == "red" && engagement.Contacts.Contains(arg), "our approach's contact");
        Assert.True(boats.AtSea && engagement.Contacts.Contains(boats), "the missile boats sortie into it");
        BattlePlan plan = sim.Battles.Plan(engagement, new Deployment { TaskForces = { arg } });
        Assert.True(plan.Units.Any(u => u.SideId == "red" && u.Kind == BattleUnitKind.Aircraft && u.Squadron != null && u.Flight == null), "its field's ready aircraft take off");
        // (Its batteries by its stock as it is now, its fixed garrison: a SAM site and 2 ground units.)
        List<string> defenders = sim.Invasions.DefendersOf(fuzhou);
        Assert.True(plan.Units.Where(u => u.Kind == BattleUnitKind.Land && u.SideId == "red").Select(u => u.UnitIni).OrderBy(u => u).SequenceEqual(defenders.OrderBy(u => u))
                    && defenders.Contains("wp_sam_site_sa-2") && defenders.Count >= 3 + sim.Invasions.Batteries(fuzhou), $"its land units ashore ({string.Join(", ", defenders)})");
        Assert.True(plan.Units.Where(u => u.TaskForce == boats && u.ShipIndex == 0).All(u => GeoPoint.DistanceNm(u.Position, boats.Position) < 0.01), $"the boats where they are, at the port (their leader; the others on their stations)");
        sim.Invasions.CallOff(engagement);
        Assert.True(sim.State.PendingEngagement == null && arg.Mission == null, "called off: the landing broken off");
        Assert.True(boats.DestinationPortId == "fuzhou", "the boats go back in");
    }

    // A battle the campaign couldn't read: the ships that sortied for the approach go back in all the same.
    public static void SortiedShipsGoBackInWhenABattleIsAbandoned()
    {
        CampaignSim sim = World();
        TaskForce landing = sim.State.TaskForces.First(t => t.Name == "Amphibious Group");
        Out(sim, landing, "sasebo", 40);
        Red(sim).Tasks.Add(new InvasionTask { MoverId = landing.Id, BaseId = "sasebo", Opening = true });
        for (int step = 0; step < 5 && sim.State.PendingEngagement == null; step++)
            sim.Advance(sim.State.Now.AddMinutes(1));
        Engagement engagement = sim.State.PendingEngagement;
        List<TaskForce> sortied = engagement.Landing.Sortied.Select(id => sim.State.TaskForces.First(t => t.Id == id)).ToList();
        Assert.True(sortied.Count > 0, "(ships sortied)");
        sim.Battles.Abandon(sim.Battles.Plan(engagement, new Deployment()));
        Assert.True(sortied.All(t => t.DestinationPortId == "sasebo"), "back in");
    }

    // Every land unit of every base stands on land: on the heightmap's solid land round the base (its cell and its eight
    // neighbours), or, on an atoll too small for a cell, on the base itself; the real campaign's whole garrisons have room;
    // every land unit the real campaign names is the game's, and every nation has SAM sites.
    public static void LandUnitsStandOnLand()
    {
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(real.bounds, TestPaths.Heightmap), real.bounds);
        var islands = new List<string>();
        foreach (BaseDefinition b in real.bases)
        {
            int wanted = Invasions.MostDefenders(real, b);
            List<GeoPoint> spots = Battles.LandSpots(nav, new GeoPoint(b.lat, b.lon), wanted, out bool onBase);
            Assert.True(spots.Count == wanted, $"{b.name}: room for {wanted} ({spots.Count})");
            if (onBase)
                islands.Add(b.id);
            else
                Assert.True(spots.All(p => nav.IsSolidLand(p, Battles.LandSpotMinM, around: false)), $"{b.name}: every one on land");
        }
        Assert.True(islands.All(id => new[] { "wake", "midway", "kwajalein" }.Contains(id)), $"only the atolls stand on the base itself ({string.Join(", ", islands)})");
        string landUnits = Path.Combine(TestPaths.Units, "land_units");
        foreach (string unit in real.ground.garrisons.Values.Concat(real.ground.airDefence.Values).Concat(real.ground.troops.Values).SelectMany(l => l))
            Assert.True(File.Exists(Path.Combine(landUnits, ForceDefinition.ParseUnit(unit).Item1 + ".ini")), $"{unit} is the game's");
        Assert.True(real.ground.airDefence.Count >= 5 && real.ground.airDefence.Values.All(l => l.Count > 0), "every nation has SAM sites");
    }
}
