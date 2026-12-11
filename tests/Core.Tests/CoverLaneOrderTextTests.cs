using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// A player could sail into a Cover lane order's circle and nothing counted, and could not tell which row of
// the Cover a lane list the order meant. The order's card, its briefing's EXECUTION, its progress and its failure say that only the mission Cover
// a lane on the ordered stretch counts (AdmiraltyLanes, OrderBriefing, Admiralty.ProgressOf, AdmiraltyOutcomes.TimeUpWhy); the rule they
// describe pinned (a group in the circle on another mission adds nothing); the list puts the ordered stretch first, "ORDERED · ...", from
// however far down (Admiralty.CoverLaneChoices, Missions.CoverLaneRow); the first orders of the campaigns name the mission.
internal static class CoverLaneOrderTextTests
{
    private static NavGrid _nav;

    // East Asia 1985 as LaneWatchTests has it: the fog off, no aircraft, no group at sea, the lanes weighed once, red asleep.
    private static CampaignSim Fixture()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.fogOfWar = false;
        _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _nav, catalog);
        sim.State.Squadrons.Clear();
        sim.State.TaskForces.RemoveAll(t => t.AtSea);
        sim.State.Now = sim.State.Now.Date.AddDays(1);
        sim.Lanes.Update();
        sim.Attrition.Update();
        SideAiState red = sim.AI.Memory("red");
        red.NextPlan = DateTime.MaxValue;
        red.NextReact = DateTime.MaxValue;
        red.Tasks.Clear();
        return sim;
    }

    // A blue segment that is its lane's alone, every other segment of its lane secure, a blue warship group in port within reach (LaneWatchTests.Lone).
    private static LaneSegment Lone(CampaignSim sim)
    {
        foreach (SupplyLane lane in sim.Lanes.Network.LanesOf("blue").OrderBy(l => l.Key, StringComparer.Ordinal))
            foreach (LaneSegment segment in lane.Segments.Where(s => !s.Shared && s.LengthNm >= 40))
            {
                if (lane.Segments.Any(s => s != segment && sim.Lanes.StateOf(s).Quality < Lanes.SecureAt))
                    continue;
                if (sim.State.TaskForces.Any(t => t.SideId == "blue" && !t.AtSea && t.Convoy == null && t.Ships.Count >= 2 && sim.Lanes.Warship(t)
                                                  && GeoPoint.DistanceNm(t.Position, segment.Mid) <= 5000))
                    return segment;
            }
        throw new Exception("no lone blue segment with a group near");
    }

    private static TaskForce Group(CampaignSim sim, GeoPoint at, string side, params string[] units)
    {
        var group = new TaskForce { Id = sim.State.NextId(), Name = $"Test group {sim.State.TaskForces.Count}", SideId = side, Position = at, SpeedKnots = 20 };
        foreach (string unit in units)
        {
            var hull = new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = unit, Fuel = 1 };
            Logistics.Fill(hull, sim.Catalog.Ship(unit));
            group.Ships.Add(hull);
        }
        sim.State.TaskForces.Add(group);
        return group;
    }

    // The Admiralty's Cover lane offer on a lone segment of ours down to 40 % with an enemy submarine on it (LaneWatchTests.AdmiraltyOffersCoverLane).
    private static (CampaignSim Sim, LaneSegment Segment, AdmiraltyOrder Order) Offered()
    {
        CampaignSim sim = Fixture();
        sim.Admiralty.IntelChanceScale = 0;
        LaneSegment segment = Lone(sim);
        Group(sim, segment.Mid, "red", "wp_ssn_test");
        sim.State.Now = sim.State.Now.AddHours(1);
        sim.Lanes.Update();
        sim.Lanes.StateOf(segment).Quality = 40;
        foreach (LaneSegment other in sim.Lanes.Network.SegmentsOf("blue").Where(s => s != segment && sim.Lanes.StateOf(s).Quality < Admiralty.CoverBelow))
            sim.Lanes.StateOf(other).Quality = 80;
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextIntelWatch = sim.State.Now;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.Admiralty.Update(0);
        AdmiraltyOrder order = sim.Admiralty.Standing.SingleOrDefault(o => o.Kind == OrderKind.CoverLane);
        Assert.True(order != null && order.SegmentId == segment.Id, $"(a Cover lane offer: {string.Join(", ", sim.Admiralty.Standing.Select(o => o.Title))})");
        return (sim, segment, order);
    }

    // The card names the mission and says the circle alone counts nothing; the briefing's EXECUTION says what counts, naming the lane, in place
    // of "Area: within 50 nm of a point".
    public static void TheCardAndTheBriefingSayWhatCounts()
    {
        var (sim, segment, order) = Offered();
        Assert.True(order.Briefing.Contains("the mission Cover a lane (Escort and cover) on that stretch") && order.Briefing.Contains("Sailing into the circle without that mission does not count.")
                    && !order.Briefing.Contains("Cover lane order"), order.Briefing);
        string briefing = OrderBriefing.Of(sim, order).Text();
        Assert.True(!briefing.Contains("Area: within"), $"no area line: {briefing}");
        Assert.True(briefing.Contains($"Counts: only the hours a warship group or patrol aircraft of yours is on the mission Cover a lane on this stretch of {Missions.LaneName(segment)}, within {Lanes.CorridorNm:0} nm of it.")
                    && briefing.Contains("being in it on another mission counts nothing"), briefing);
    }

    // Under way: "none now" with nobody on station; a group in the circle on Patrol adds nothing; the same group on Cover a lane on the stretch
    // adds its hours and is named; at the deadline, the failure says what alone counts.
    public static void TheProgressAndTheFailureSayWhatCounts()
    {
        var (sim, segment, order) = Offered();
        sim.Admiralty.Accept(order);
        Assert.True(order.Status == OrderStatus.Active, "(accepted)");
        Assert.True(sim.Admiralty.ProgressOf(order).EndsWith("(counts while a group or patrol aircraft of yours is on Cover a lane on this stretch: none now)")
                    && sim.Admiralty.ProgressOf(order).StartsWith($"0 of {order.Required} h covering {Missions.LaneName(segment)}"), sim.Admiralty.ProgressOf(order));
        TaskForce group = Group(sim, segment.Mid, "blue", "usn_ff_knox", "usn_dd_test");
        Assert.True(sim.Missions.Patrol(group, segment.Mid) == null, "(on Patrol in the circle)");
        sim.State.Now = sim.State.Now.AddHours(1);
        group.Position = segment.Mid;
        sim.Admiralty.Update(1);
        Assert.True(order.Progress == 0 && sim.Admiralty.ProgressOf(order).EndsWith(": none now)"), $"in the circle on Patrol: nothing ({sim.Admiralty.ProgressOf(order)})");
        Assert.True(sim.Missions.CoverLane(group, segment.Id) == null, "(Cover a lane on the stretch)");
        sim.State.Now = sim.State.Now.AddHours(1);
        group.Position = segment.Mid;
        sim.Admiralty.Update(1);
        Assert.True(order.Progress == 1 && sim.Admiralty.ProgressOf(order).EndsWith($": {group.Name} now)"), $"on Cover a lane: counted, named ({sim.Admiralty.ProgressOf(order)})");
        order.Deadline = sim.State.Now;
        sim.Admiralty.Update(0);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(order.Status == OrderStatus.Failed && outcome?.Why != null && outcome.Why.StartsWith("Time ran out at ")
                    && outcome.Why.Contains($"with 1 of {order.Required} h covering {Missions.LaneName(segment)}.")
                    && outcome.Why.EndsWith(" Only hours on the mission Cover a lane on the ordered stretch count; being in the area on another mission does not."), outcome?.Why);
    }

    // (Part 2) The list for a unit far from the ordered stretch: it first, marked, then the nearest, 8 in all; with no order under way (or one
    // only offered), the nearest as before; the enemy's side sees none of ours.
    public static void TheOrderedStretchComesFirstInTheList()
    {
        CampaignSim sim = Fixture();
        List<LaneSegment> ours = sim.Lanes.Network.SegmentsOf("blue").ToList();
        GeoPoint from = ours[0].Mid;
        List<LaneSegment> nearest = ours.OrderBy(s => s.DistanceNm(from)).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
        Assert.True(nearest.Count > 9, $"(more stretches than the list holds: {nearest.Count})");
        Assert.True(sim.Admiralty.CoverLaneChoices("blue", from, 8).SequenceEqual(nearest.Take(8)), "no order: the nearest 8, as before");
        LaneSegment far = nearest.Last();
        var order = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.CoverLane, SegmentId = far.Id, Status = OrderStatus.Offered, Title = "Cover the far lane" };
        sim.State.AdmiraltyOrders.Add(order);
        Assert.True(sim.Admiralty.CoverOrderOn("blue", far.Id) == null && sim.Admiralty.CoverLaneChoices("blue", from, 8).SequenceEqual(nearest.Take(8)), "only offered: as before");
        order.Status = OrderStatus.Active;
        Assert.True(sim.Admiralty.CoverOrderOn("blue", far.Id) == order && sim.Admiralty.CoverOrderOn("red", far.Id) == null && sim.Admiralty.CoverOrderOn("blue", nearest[0].Id) == null,
                    "under way: its stretch, its side's");
        List<LaneSegment> list = sim.Admiralty.CoverLaneChoices("blue", from, 8);
        Assert.True(list.Count == 8 && list[0] == far && list.Skip(1).SequenceEqual(nearest.Take(7)), $"the ordered stretch first, {nearest.Count - 1} stretches down, then the nearest 7");
        string name = Missions.LaneName(far);
        string plain = $"{char.ToUpperInvariant(name[0])}{name.Substring(1)} · 42 % · 180 nm";
        Assert.True(Missions.CoverLaneRow(far, 42, 180, ordered: true) == "ORDERED · " + plain && Missions.CoverLaneRow(far, 42, 180, ordered: false) == plain,
                    Missions.CoverLaneRow(far, 42, 180, ordered: true));
    }

    // What runs only in the game, read from the source: the right-click menu's and the MISSION panel's list (OrdersMenu) takes its rows from
    // CoverLaneChoices and CoverLaneRow, its tips no longer call the mission "a Cover lane order"; the lane's tooltip (LaneLayer) names the
    // order on its stretch; the Guide says what counts.
    private static string Source(params string[] path) =>
        System.IO.File.ReadAllText(System.IO.Path.Combine(new[] { System.IO.Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src" }.Concat(path).ToArray()));

    public static void TheMenuTheTooltipAndTheGuideAreWired()
    {
        string menu = Source("UI", "Map", "OrdersMenu.cs");
        Assert.True(menu.Contains("sim.Admiralty.CoverLaneChoices(mover.SideId, mover.Position, EscortChoices)") && menu.Contains("Missions.CoverLaneRow(segment, quality, nm, ordered != null)"),
                    "the list's rows from Core");
        Assert.True(!menu.Contains("counts it as a Cover lane order") && menu.Contains("the stretch counts it as covered (what an Admiralty"), "the tips: covered, not a Cover lane order");
        string layer = Source("UI", "Map", "LaneLayer.cs");
        Assert.True(layer.Contains("_sim.Admiralty.CoverOrderOn(segment.SideId, segment.Id)") && layer.Contains("asks for this stretch"), "the lane's tooltip names the order");
        string guide = Source("UI", "Strategy", "GuideViewModel.cs");
        Assert.True(guide.Contains("A lane to cover counts only the hours a warship group or patrol aircraft of yours is on the mission Cover a lane"), "the Guide's line");
    }

    // The first orders written in the campaigns name the mission as the MISSION panel does, never "a Cover lane order".
    public static void TheFirstOrdersNameTheMission()
    {
        int lanes = 0;
        foreach (string id in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising", "black_sea_1985_tutorial" })
        {
            CampaignDefinition campaign = CampaignDefinition.Load(TestPaths.Campaign(id));
            foreach (CareerStartDefinition start in campaign.careerStarts?.starts ?? new List<CareerStartDefinition>())
            {
                string briefing = start.firstOrder?.briefing;
                if (briefing == null)
                    continue;
                Assert.True(!briefing.Contains("Cover lane order"), $"{id} {start.id}: {briefing}");
                if (start.firstOrder.kind == "coverLane")
                {
                    Assert.True(briefing.Contains("the mission Cover a lane (MISSION, Escort and cover)"), $"{id} {start.id}: {briefing}");
                    lanes++;
                }
            }
        }
        Assert.True(lanes == 8, $"the eight lane covers ({lanes})");
    }
}
