using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G11, CSAR) The rescue order on the campaign map: which battles bring one and how rarely, whom it
// is about, its clock from the battle's end, a ship or submarine in the ring for 2 hours, what it pays and that nothing is lost by missing it, Career, and the save.
internal static class RescueOrderTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static readonly GeoPoint OpenSea = new GeoPoint(30.0, 132.0);
    private const string A6 = "usn_a-6e", A7 = "usn_a-7e";

    // The test world with the Pacific's command, catalogued A-6E 82 and A-7E 55; the staff quiet; only DESRON 15 (and any `keep`) at sea for the player's side.
    private static CampaignSim World(bool career = false, CommandLevel? postLevel = null, string keep = null, bool fog = false, bool parentPost = false)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = fog;
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
            c.catalogue.RemoveAll(e => e.unit == A6 || e.unit == A7);
            c.catalogue.Add(new CatalogueEntry { unit = A6, side = "blue", aircraft = true, cost = 82 });
            c.catalogue.Add(new CatalogueEntry { unit = A7, side = "blue", aircraft = true, cost = 55 });
        });
        sim.State.NewRules = true;
        sim.State.WarWill.Starts["blue"] = sim.State.WarWill.Starts["red"] = WarWill.Max;
        sim.State.WarWill.Will["blue"] = sim.State.WarWill.Will["red"] = 100;
        sim.State.TaskForces.RemoveAll(t => t.AtSea && t.Name != "DESRON 15" && t.Name != keep);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Player = PlayerCommander.Make(sim.State.Definition, career ? CampaignMode.Career : CampaignMode.TheatreCommander, "US", "James Harlan", "surface");
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        sim.State.NextOperation = sim.State.Now.AddDays(30);
        if (career)
        {
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            CommandNode own = sim.State.Command.NodeOf(Group(sim).Id);
            CommandNode node = parentPost ? sim.State.Command.Node(own.ParentId) : postLevel == null ? own : sim.State.Command.Nodes.First(n => n.Level == postLevel);
            string refused = Career.SetPlayerNode(sim.State, node, tell: false);
            Assert.True(refused == null, refused);
        }
        return sim;
    }

    private static TaskForce Group(CampaignSim sim) => sim.State.TaskForces.First(t => t.Name == "DESRON 15");

    private static int _engagement = 9500;

    // A battle at OpenSea with DESRON 15 near; `victory` the player's outcome (false: lost); what was left in the water, set by the caller.
    private static BattlePlan Battle(CampaignSim sim, bool? victory = false, bool autoResolved = false, double offNm = 100)
    {
        TaskForce ours = Group(sim);
        if (!ours.AtSea)
            sim.Orders.Sortie(ours);
        ours.Position = GeoPoint.Offset(OpenSea, 180, offNm);
        ours.Route.Clear();
        var plan = new BattlePlan();
        plan.Engagement = new Engagement { Id = ++_engagement, Point = OpenSea, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        var report = new BattleReport { EngagementId = plan.Engagement.Id, PlayerSideId = "blue", AutoResolved = autoResolved };
        report.Sides["blue"] = new SideResult { SideId = "blue", Victory = victory == true };
        report.Sides["red"] = new SideResult { SideId = "red", Victory = victory == false };
        sim.State.Reports.Add(report);
        return plan;
    }

    private static int _raft = 700;

    private static void Aircrew(BattlePlan plan, string ini = A6) =>
        plan.Adrift.Add(new RaftAdrift { RaftId = ++_raft, CrewId = _raft, RaftIni = Rescues.AircrewRaft, People = 2, Ours = true, Aircrew = true, OriginIni = ini });

    private static void ShipCrew(BattlePlan plan) =>
        plan.Adrift.Add(new RaftAdrift { RaftId = ++_raft, CrewId = _raft, RaftIni = "all_life_raft", People = 40, Ours = true });

    private static AdmiraltyOrder Offer(CampaignSim sim, BattlePlan plan) => sim.Admiralty.OfferRescue(plan, new HashSet<string>());

    private static AdmiraltyOrder Offered(CampaignSim sim)
    {
        BattlePlan plan = Battle(sim);
        Aircrew(plan);
        Aircrew(plan, A7);
        ShipCrew(plan);
        AdmiraltyOrder order = Offer(sim, plan);
        Assert.True(order != null, "the order is offered");
        return order;
    }

    private static void Pass(CampaignSim sim, double hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.Admiralty.Update(hours);
    }

    private static void IntoTheRing(CampaignSim sim, TaskForce group, AdmiraltyOrder order)
    {
        group.Position = GeoPoint.Offset(order.Area, 90, 5);
        group.Route.Clear();
    }

    // --- Which battles, how rarely ------------------------------------------------------------------------------------------

    public static void ALostBattleLeavingCrewsBringsAnOrder()
    {
        CampaignSim sim = World();
        DateTime now = sim.State.Now;
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Kind == OrderKind.Rescue && order.Status == OrderStatus.Offered && order.SideId == "blue", $"offered: {order.Kind} {order.Status}");
        Assert.True(order.Title.StartsWith("Rescue the crews "), order.Title);
        Assert.True(order.AreaNm == Rescues.RescueRingNm && order.Area.Lat == OpenSea.Lat && order.Required == 2 && order.HoldShips == 1, "a ring at the battle, 2 hours, any one ship");
        Assert.True(order.OfferLapses == now.AddHours(12), $"they last 12 h from the battle: {order.OfferLapses:u}");
        Assert.True(order.RescueCrews.Count == 3 && order.RescueCrews.Sum(c => c.Points) == 41 + 27 + 25, $"half the A-6E, half the A-7E, 25 the ship: {string.Join(", ", order.RescueCrews.Select(c => c.Points))}");
        Assert.True(order.RewardPoints == 93 && order.RewardRenown == 74, $"the pay: {order.RewardPoints}, {order.RewardRenown}");
        Assert.True(sim.Admiralty.RescuesOpen.Single() == order && !sim.Admiralty.Standing.Contains(order), "it stands apart from the orders' room");
        Assert.True(AdmiraltyList.KindTag(order.Kind) == "RESCUE" && Admiralty.CategoryOf(order.Kind) == OrderCategory.Defensive, "its tag and colour");
        Assert.True(sim.State.NextRescue == now.AddDays(3), "the next not within 3 days");
    }

    public static void NotForOneCrewNorAWinNorTooSoon()
    {
        CampaignSim sim = World();
        BattlePlan one = Battle(sim);
        Aircrew(one);
        Assert.True(Offer(sim, one) == null, "one crew: no order");
        BattlePlan won = Battle(sim, victory: true);
        Aircrew(won);
        ShipCrew(won);
        Assert.True(Offer(sim, won) == null, "a win: our ships are there");
        BattlePlan draw = Battle(sim, victory: null);
        Aircrew(draw);
        ShipCrew(draw);
        Assert.True(Offer(sim, draw) == null, "a draw fought to its end: no order");
        draw.LeftUnderFire = true;
        Assert.True(Offer(sim, draw) != null, "a draw left under fire: the enemy holds the area");
        BattlePlan again = Battle(sim);
        Aircrew(again);
        ShipCrew(again);
        Assert.True(Offer(sim, again) == null, "one open at a time");
        sim.Admiralty.Decline(sim.Admiralty.RescuesOpen.Single());
        Assert.True(Offer(sim, again) == null, "declined: still not within 3 days");
        sim.State.Now = sim.State.NextRescue;
        Assert.True(Offer(sim, again) != null, "3 days on, another");
    }

    public static void AStrikeOrALandBattleBringsNone()
    {
        CampaignSim sim = World();
        BattlePlan plan = Battle(sim);
        Aircrew(plan);
        ShipCrew(plan);
        sim.State.Reports.Last().Strike = "Air strike";
        Assert.True(Offer(sim, plan) == null, "an air strike on a base: none");
        BattlePlan ashore = Battle(sim);
        Aircrew(ashore);
        ShipCrew(ashore);
        ashore.Engagement.Point = new GeoPoint(44.0, 127.0);
        Assert.True(Offer(sim, ashore) == null, "a point far ashore: none");
        BattlePlan port = Battle(sim);
        Aircrew(port);
        ShipCrew(port);
        port.Engagement.Landing = new Landing { Ashore = true, BaseId = "sasebo", AttackerSideId = "red" };
        Assert.True(Offer(sim, port) == null, "a battle ashore at a port, water near or not: none");
    }

    // (A contact's point is midway between the two sides: it can fall on an island they were either side of.)
    public static void APointOnAnIslandMovesToTheNearestSea()
    {
        CampaignSim sim = World();
        BattlePlan plan = Battle(sim, offNm: 60);
        Aircrew(plan);
        ShipCrew(plan);
        plan.Engagement.Point = new GeoPoint(23.5, 121.0);
        Group(sim).Position = new GeoPoint(23.5, 122.5);
        AdmiraltyOrder order = Offer(sim, plan);
        GeoPoint water = sim.Nav.AtSea(plan.Engagement.Point);
        Assert.True(order != null, $"a midpoint on Taiwan still brings an order: sea at {water.Lat:0.00},{water.Lon:0.00}, {GeoPoint.DistanceNm(water, plan.Engagement.Point):0} nm, navigable {sim.Nav.IsNavigable(water)}, same sea {sim.Nav.SameSea(Group(sim).Position, water)}");
        Assert.True(sim.Nav.IsNavigable(order.Area) && GeoPoint.DistanceNm(order.Area, plan.Engagement.Point) <= Rescues.RescueSnapNm, $"at sea: {order.Area.Lat:0.00}, {order.Area.Lon:0.00}");
    }

    public static void AutoResolvedCountsACarriersAircraft()
    {
        CampaignSim sim = World();
        BattlePlan plan = Battle(sim, autoResolved: true);
        plan.Units.Add(new BattleUnit { Tag = "cv", SideId = "blue", UnitIni = "usn_cv_midway", Kind = BattleUnitKind.Ship, Hull = new Hull { Id = 88, Name = "Midway CV-41", UnitIni = "usn_cv_midway" } });
        foreach (int i in Enumerable.Range(0, 4))
            plan.WingLost.Add(("blue", "cv", A6));
        plan.WingLost.Add(("red", "enemy", A6));
        AdmiraltyOrder order = sim.Admiralty.OfferRescue(plan, new HashSet<string>());
        Assert.True(order != null && order.RescueCrews.Count == 2 && order.RescueCrews.All(c => c.Aircrew && c.Whose == "Midway CV-41's air wing" && c.Points == 41),
                    $"half of 4 of her wing, the enemy's left out: {string.Join(", ", order?.RescueCrews.Select(c => c.Whose) ?? new string[0])}");
    }

    public static void TheListOfCrewsStaysShort()
    {
        var crews = new List<RescueCrew>();
        crews.AddRange(Enumerable.Range(0, 3).Select(i => new RescueCrew { Aircrew = true, Name = "F-14A crew" }));
        crews.Add(new RescueCrew { Aircrew = true, Name = "A-7E crew" });
        crews.Add(new RescueCrew { Name = "Knox FF-1052" });
        crews.Add(new RescueCrew { Name = "Perry FFG-7" });
        crews.Add(new RescueCrew { Name = "Hewitt DD-966" });
        crews.Add(new RescueCrew { Name = "Oldendorf DD-972" });
        string text = Rescues.CrewsText(crews);
        Assert.True(text == "3 F-14A crews, the A-7E crew, the survivors of Knox FF-1052, the survivors of Perry FFG-7 and 2 more crews", text);
        Assert.True(Rescues.CrewsText(crews.Skip(3).Take(2)) == "the A-7E crew and the survivors of Knox FF-1052", Rescues.CrewsText(crews.Skip(3).Take(2)));
    }

    public static void NothingInReachNoOrder()
    {
        CampaignSim sim = World();
        sim.State.TaskForces.RemoveAll(t => t.SideId == "blue" && t.Name != "DESRON 15");
        BattlePlan plan = Battle(sim, offNm: 1500);
        Aircrew(plan);
        ShipCrew(plan);
        Assert.True(Offer(sim, plan) == null, "nothing of ours can arrive in time: no order");
        Assert.True(sim.State.NextRescue == default, "and the gap isn't started by nothing");
    }

    public static void AutoResolvedCountsHalfOfWhatWasLost()
    {
        CampaignSim sim = World();
        BattlePlan plan = Battle(sim, autoResolved: true);
        foreach (int i in Enumerable.Range(0, 3))
            plan.Units.Add(new BattleUnit { Tag = $"air{i}", SideId = "blue", UnitIni = A6, Kind = BattleUnitKind.Aircraft, GroupName = "Viper 1" });
        foreach (int i in Enumerable.Range(0, 3))
            plan.Units.Add(new BattleUnit { Tag = $"ship{i}", SideId = "blue", UnitIni = "usn_ff_knox", Kind = BattleUnitKind.Ship, Hull = new Hull { Id = 90 + i, Name = $"Knox {i}", UnitIni = "usn_ff_knox" } });
        plan.Units.Add(new BattleUnit { Tag = "sub", SideId = "blue", UnitIni = "usn_ssn_sturgeon", Kind = BattleUnitKind.Submarine, Hull = new Hull { Id = 99, Name = "Silversides", UnitIni = "usn_ssn_sturgeon" } });
        plan.Units.Add(new BattleUnit { Tag = "enemy", SideId = "red", UnitIni = A6, Kind = BattleUnitKind.Aircraft });
        var lost = new HashSet<string>(plan.Units.Select(u => u.Tag));
        AdmiraltyOrder order = sim.Admiralty.OfferRescue(plan, lost);
        Assert.True(order != null && order.RescueCrews.Count == 4, $"half of 3 aircraft and half of 3 ships, rounded up, no submarine: {order?.RescueCrews.Count}");
        Assert.True(order.RescueCrews.Count(c => c.Aircrew) == 2 && order.RescueCrews.First(c => !c.Aircrew).Name == "Knox 0" && order.RescueCrews.First().Whose == "Viper 1", "who they are");
    }

    public static void ThePayIsCapped()
    {
        CampaignSim sim = World();
        BattlePlan plan = Battle(sim);
        foreach (int i in Enumerable.Range(0, 5))
            Aircrew(plan);
        AdmiraltyOrder order = Offer(sim, plan);
        Assert.True(order.RewardPoints == Rescues.RescueMostPoints && order.RewardRenown == 80, $"at most 100: {order.RewardPoints}, {order.RewardRenown}");
    }

    public static void CrewsPickedUpInTheBattleDontCount()
    {
        CampaignSim sim = World();
        BattlePlan plan = Battle(sim);
        Aircrew(plan);
        int saved = _raft;
        ShipCrew(plan);
        plan.Rescues.Add(new RaftPickup { RaftId = saved, CrewId = saved, People = 1, RaftOurs = true, RescuerOurs = true, Aircrew = true });
        Assert.True(Offer(sim, plan) == null, "of two crews one was picked up: one left, no order");
    }

    // --- Carrying it out ------------------------------------------------------------------------------------------------------

    public static void AShipInTheRingForTwoHoursSavesThem()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        TaskForce group = Group(sim);
        Assert.True(sim.Admiralty.Accept(order) == null && order.Status == OrderStatus.Active, "accepted");
        Assert.True(sim.Admiralty.RescueLine(order).Contains("nobody in the ring"), sim.Admiralty.RescueLine(order));
        int points = sim.State.PointsOf("blue"), renown = sim.State.RenownOf("blue");
        double will = sim.State.WarWill.Will["blue"];
        Pass(sim, 1);
        Assert.True(order.Progress == 0, "outside the ring nothing counts");
        IntoTheRing(sim, group, order);
        Pass(sim, 1);
        Assert.True(order.Status == OrderStatus.Active && order.Progress == 1 && sim.Admiralty.RescueLine(order).Contains("DESRON 15 in the ring: 1 of 2 h"), sim.Admiralty.RescueLine(order));
        group.Position = GeoPoint.Offset(order.Area, 90, 60);
        Pass(sim, 1);
        Assert.True(order.Progress == 1 && order.Status == OrderStatus.Active, "leaving stops the count, not the order");
        IntoTheRing(sim, group, order);
        Pass(sim, 1);
        Assert.True(order.Status == OrderStatus.Completed, $"two hours in all: {order.Status}");
        Assert.True(sim.State.PointsOf("blue") == points + 93 && sim.State.RenownOf("blue") == renown + 74, "paid");
        Assert.True(Math.Abs(sim.State.WarWill.Will["blue"] - will - 0.6) < 1e-6, $"+0.2 war will a crew: {sim.State.WarWill.Will["blue"] - will}");
        OrderOutcome paper = sim.State.Outcomes.Last();
        Assert.True(paper.Status == OrderStatus.Completed && paper.Why.Contains("DESRON 15 picked up") && paper.Why.Contains("a ship's crew") && Math.Abs(paper.RescueWill - 0.6) < 1e-9, paper.Why);
    }

    public static void ASubmarineCountsAConvoyDoesnt()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.Admiralty.Accept(order);
        TaskForce group = Group(sim);
        group.Convoy = new Convoy();
        IntoTheRing(sim, group, order);
        Pass(sim, 1);
        Assert.True(order.Progress == 0, "a convoy doesn't count");
        group.Convoy = null;
        group.Ships.Clear();
        group.Ships.Add(new Hull { Id = 77, Name = "Omaha SSN-692", UnitIni = "usn_ssn_los_angeles" });
        Assert.True(sim.Catalog.IsSubmarine(group.Ships[0].UnitIni) && sim.Admiralty.HoldingThere(order) == 1, "one submarine is enough");
        Pass(sim, 2);
        Assert.True(order.Status == OrderStatus.Completed, $"a submarine saves them: {order.Status}");
    }

    public static void AGroupInPortInTheRingHasToSail()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.Admiralty.Accept(order);
        TaskForce group = Group(sim);
        group.Position = GeoPoint.Offset(order.Area, 90, 5);
        group.PortId = "yokosuka";
        Assert.True(!group.AtSea && !sim.Admiralty.RescueReach(order).Any(f => f.Group == group && f.InRing), "in port is not in the ring");
    }

    // The nearest enemy, from the side's own picture only.
    public static void TheEnemyNearThemIsOnlyWhatWeHaveSeen()
    {
        CampaignSim sim = World(fog: true, keep: "East Sea Fleet Destroyer Flotilla");
        AdmiraltyOrder order = Offered(sim);
        TaskForce enemy = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        if (!enemy.AtSea)
            sim.Orders.Sortie(enemy);
        enemy.Position = GeoPoint.Offset(order.Area, 90, 40);
        Assert.True(sim.Admiralty.RescueEnemySeen(order) == null, "no contact held: nothing to say, though she is there");
        var contact = new Contact { MoverId = enemy.Id, Kind = ContactKind.Surface, Position = GeoPoint.Offset(order.Area, 0, 80), LastSeen = sim.State.Now.AddHours(-2), Count = 3, Identified = true, Name = "Sovremenny group", SideId = "red" };
        sim.State.IntelOf("blue").Contacts[enemy.Id] = contact;
        string seen = sim.Admiralty.RescueEnemySeen(order);
        Assert.True(seen == "Sovremenny group, 2 h ago, 80 nm north", seen ?? "null");
        contact.Identified = false;
        Assert.True(sim.Admiralty.RescueEnemySeen(order).StartsWith("An enemy group, "), sim.Admiralty.RescueEnemySeen(order));
    }

    public static void TheClockRunsFromTheBattle()
    {
        CampaignSim sim = World();
        DateTime battle = sim.State.Now;
        AdmiraltyOrder order = Offered(sim);
        Pass(sim, 6);
        Assert.True(order.Status == OrderStatus.Offered, "still offered at 6 h");
        sim.Admiralty.Accept(order);
        Assert.True(order.Deadline == battle.AddHours(12), $"accepting late adds no time: {order.Deadline:u}");
    }

    public static void NotReachedIsLostWithNoPaperNorPenalty()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        sim.Admiralty.Accept(order);
        int papers = sim.State.Outcomes.Count, renown = sim.State.RenownOf("blue");
        Pass(sim, 12.5);
        Assert.True(order.Status == OrderStatus.Lapsed, $"lost: {order.Status}");
        Assert.True(sim.State.Outcomes.Count == papers && sim.State.RenownOf("blue") == renown, "no paper, no penalty");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains("could not be reached in time and are lost")), "one line in the messages");
    }

    public static void LeftUnansweredIsLostToo()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        int papers = sim.State.Outcomes.Count;
        Pass(sim, 12.5);
        Assert.True(order.Status == OrderStatus.Lapsed && sim.State.Outcomes.Count == papers, "offered and never answered: lost, no paper");
    }

    public static void TheNavalMessageSaysWhat()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        string text = string.Join(" | ", OrderBriefing.Of(sim, order).Sections.SelectMany(s => s.Lines));
        Assert.True(text.Contains("left the") && text.Contains("a ship's crew") && text.Contains("within 20 nm") && text.Contains("2 hours") && text.Contains("Within reach: DESRON 15")
                    && text.Contains("Not reached: no penalty") && text.Contains("+93 points") && text.Contains("war will +0.6") && !text.Contains("Failed"), text);
    }

    public static void TheSeaIsNamed()
    {
        string sea = Rescues.SeaAt(Pacific, new GeoPoint(26.0, 125.0));
        Assert.True(sea == "the East China Sea", $"the part before \"and the\": {sea}");
        Assert.True(Rescues.SeaAt(Pacific, new GeoPoint(-80, 0)) == null, "nowhere: none");
    }

    // --- Career ---------------------------------------------------------------------------------------------------------------

    public static void ACaptainHasItOnTopOfHisOrder()
    {
        CampaignSim sim = World(career: true);
        var standing = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Barrier, Status = OrderStatus.Active, Title = "Barrier", Deadline = sim.State.Now.AddDays(4), Area = OpenSea, AreaNm = 30, Required = 400 };
        sim.State.AdmiraltyOrders.Add(standing);
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Status == OrderStatus.Active && standing.Status == OrderStatus.Active, $"under way on receipt, beside his order: {order.Status}");
        Assert.True(order.Deadline == sim.State.Now.AddHours(12), "the crews' clock");
        int before = sim.State.Service.Events.Sum(e => e.Points);
        IntoTheRing(sim, Group(sim), order);
        Pass(sim, 1);
        Pass(sim, 1);
        Assert.True(order.Status == OrderStatus.Completed && sim.State.Service.Events.Sum(e => e.Points) == before + Admiralty.OrderPoints, "+10 promotion points");
        OrderOutcome paper = sim.State.Outcomes.Last();
        Assert.True(paper.Career && paper.CareerPoints == Admiralty.OrderPoints && paper.RescueWill > 0, "his paper");
        Assert.True(sim.Admiralty.RescueMission(order).Contains("of yours") && sim.Admiralty.RescueTerms(order).Contains("promotion points"), "his wording");
    }

    public static void ACaptainLosesNothingIfTheyAreLost()
    {
        CampaignSim sim = World(career: true);
        AdmiraltyOrder order = Offered(sim);
        int before = sim.State.Service.Events.Sum(e => e.Points);
        Pass(sim, 12.5);
        Assert.True(order.Status == OrderStatus.Lapsed && sim.State.Service.Events.Sum(e => e.Points) == before, "no penalty");
    }

    public static void APostThatMayRefuseDeclinesAtNoCost()
    {
        CampaignSim sim = World(career: true, parentPost: true);
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Status == OrderStatus.Offered, $"an offer, not an order: {order.Status}");
        string text = string.Join(" | ", OrderBriefing.Of(sim, order).Sections.SelectMany(s => s.Lines));
        Assert.True(!text.Contains("counts as refused") && text.Contains("no penalty"), text);
        int before = sim.State.Service.Events.Sum(e => e.Points);
        Assert.True(sim.Admiralty.Decline(order) == null && order.Status == OrderStatus.Declined, "declined");
        Assert.True(sim.State.Service.Events.Sum(e => e.Points) == before, "at no cost");
        Assert.True(Career.StandingText(sim.State, sim.State.Command.Node(sim.State.Command.PlayerNodeId)) == null || !Career.StandingText(sim.State, sim.State.Command.Node(sim.State.Command.PlayerNodeId)).Contains(order.Title), "not his standing order");
    }

    public static void ARescueIsNotHisStandingOrder()
    {
        CampaignSim sim = World(career: true);
        AdmiraltyOrder order = Offered(sim);
        Assert.True(order.Status == OrderStatus.Active, "(under way)");
        string line = Career.StandingText(sim.State, sim.State.Command.Node(sim.State.Command.PlayerNodeId));
        Assert.True(line == null || !line.Contains(order.Title), line ?? "");
    }

    public static void AnAirBasePostNeverGetsOne()
    {
        CampaignSim sim = World(career: true, postLevel: CommandLevel.Base);
        BattlePlan plan = Battle(sim);
        Aircrew(plan);
        ShipCrew(plan);
        Assert.True(Offer(sim, plan) == null, "no ships to send");
    }

    // --- The save and the wiring ----------------------------------------------------------------------------------------------

    public static void ItSurvivesASave()
    {
        CampaignSim sim = World();
        AdmiraltyOrder order = Offered(sim);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = DateTime.UtcNow };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(refused == null, refused);
        AdmiraltyOrder back = loaded.AdmiraltyOrders.First(o => o.Id == order.Id);
        Assert.True(back.Kind == OrderKind.Rescue && back.RescueCrews.Count == 3 && back.RescueCrews[0].Points == order.RescueCrews[0].Points && back.RescuePlace == order.RescuePlace, "its crews and place");
        Assert.True(loaded.NextRescue == sim.State.NextRescue, "the gap");
    }

    // Through Battles.Apply, an auto-resolved battle lost: its report, its outcome and a carrier's aircraft lost as the real thing makes them.
    public static void AnAutoResolvedBattleAppliedBringsIt()
    {
        CampaignSim sim = CarrierWingTests.Sim();
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.NewRules = true;
        var point = new GeoPoint(27.5, 125.0);
        TaskForce ours = sim.State.TaskForces.First(t => t.Name == "CVBG Kitty Hawk"), enemy = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        foreach (TaskForce group in new[] { ours, enemy })
            if (!group.AtSea)
                sim.Orders.Sortie(group);
        ours.Position = point;
        ours.Route.Clear();
        enemy.Position = GeoPoint.Offset(point, 90, 40);
        var engagement = new Engagement { Id = ++_engagement, Point = point, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        engagement.Contacts.Add(ours);
        engagement.Contacts.Add(enemy);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        // Her escorts sunk and three of her fighters shot down; she herself afloat.
        string carrier = plan.Units.First(u => u.Hull == CarrierWingTests.KittyHawk(sim)).Tag;
        List<BattleUnit> ships = plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship && u.Tag != carrier).ToList();
        Assert.True(ships.Count >= 1, "(her escorts)");
        var lost = new HashSet<string>(ships.Select(u => u.Tag));
        var wing = new List<(string, string, string)> { ("blue", carrier, "usn_f-14a"), ("blue", carrier, "usn_f-14a"), ("blue", carrier, "usn_f-14a") };
        sim.Battles.Apply(plan, lost, 2, autoResolved: true, airWingLost: wing);
        BattleReport report = sim.State.Reports.Last(r => r.EngagementId == engagement.Id);
        Assert.True(report.AutoResolved && report.Outcome == "Defeat", $"{report.AutoResolved}, {report.Outcome}");
        AdmiraltyOrder order = sim.Admiralty.RescuesOpen.SingleOrDefault();
        Assert.True(order != null, "offered from the battle's end");
        Assert.True(order.RescueCrews.Count(c => c.Aircrew) == 2 && order.RescueCrews.Count(c => !c.Aircrew) == (ships.Count + 1) / 2, $"half of each, her wing's counted: {order.RescueCrews.Count}");
    }

    public static void APlayedBattleAppliedBringsIt()
    {
        CampaignSim sim = World(keep: "East Sea Fleet Destroyer Flotilla");
        TaskForce ours = Group(sim), enemy = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        foreach (TaskForce group in new[] { ours, enemy })
            if (!group.AtSea)
                sim.Orders.Sortie(group);
        ours.Position = OpenSea;
        ours.Route.Clear();
        enemy.Position = GeoPoint.Offset(OpenSea, 90, 40);
        var engagement = new Engagement { Id = ++_engagement, Point = OpenSea, PlayerSideId = "blue", EnemySideId = "red", At = sim.State.Now };
        engagement.Contacts.Add(ours);
        engagement.Contacts.Add(enemy);
        var deployment = new Deployment();
        deployment.TaskForces.Add(ours);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        Aircrew(plan);
        ShipCrew(plan);
        var lost = new HashSet<string>(plan.Units.Where(u => u.SideId == "blue" && u.Kind == BattleUnitKind.Ship).Select(u => u.Tag));
        sim.Battles.Apply(plan, lost, 2);
        Assert.True(sim.Admiralty.RescuesOpen.Count() == 1, "offered from a played battle's rafts, the ships lost being no measure of them");
        Assert.True(sim.Admiralty.RescuesOpen.Single().RescueCrews.Count == 2, "the two crews in the water");
    }
}
