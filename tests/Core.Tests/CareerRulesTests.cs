using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Career rules after the first Career test game) Where a post is sent (Admiralty.InHisArea: its own sector or
// within 300 nm of a group of his, never outside its fleet's area; a sector's its sector; a fleet's its area), a follower far up the other's
// course sailing at its own speed (Missions.Pace), the time in a rank before the next (Promotions.Earliest), and the points that are his
// command's (Economy.IncomePerDay, Career.Earns). The two rules the older tests run without (TestRunner) are on here.
internal static class CareerRulesTests
{
    private static CampaignDefinition _pacific;

    private static CampaignDefinition Pacific => _pacific ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // CareerOrdersTests' world: Pacific 1985's fleets, sectors and ranks, a Career game, DESRON 15 at sea and his post. With redDepot,
    // Vladivostok is a red depot (AdmiraltyTests.RedDepot), so red has supply lanes: the test campaign has no depot of its own.
    private static (CampaignSim Sim, TaskForce Desron) World(bool redDepot = false)
    {
        var (sim, _) = AdmiraltyTests.Threatened(edit: c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
            if (redDepot)
                AdmiraltyTests.RedDepot(c);
        });
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        sim.State.Command.Sync(sim.State);
        Post(sim, sim.State.Command.NodeOf(desron.Id), 0);
        return (sim, desron);
    }

    private static void Post(CampaignSim sim, CommandNode node, int rank)
    {
        sim.State.CareerProgress.Rank = rank;
        string refused = Career.SetPlayerNode(sim.State, node, tell: false);
        Assert.True(refused == null, refused);
        Promotions.Tick(sim.State, sim.Catalog);
    }

    private static void WithRules(Action test)
    {
        Admiralty.AreaRule = true;
        Promotions.TimeInGrade = true;
        try
        {
            test();
        }
        finally
        {
            Admiralty.AreaRule = false;
            Promotions.TimeInGrade = false;
        }
    }

    // The middle of a sector's sea.
    private static GeoPoint Label(CampaignSim sim, CommandNode sector) => sim.State.Sectors.Labels[sim.State.Sectors.Index(sector.SectorId)];

    // (Orders came 800 nm away, out of sector and fleet, and 2,000 nm away) A Captain is sent inside his own sector, or within 300 nm of his
    // group wherever it is, never outside his fleet's area; a sector's commander inside his sector; a fleet's inside its area.
    public static void APostIsSentOnlyInsideItsArea() => WithRules(() =>
    {
        var (sim, desron) = World();
        CommandTree tree = sim.State.Command;
        CommandNode post = tree.NodeOf(desron.Id), own = tree.SectorOf(post), fleet = tree.FleetOf(post);
        Assert.True(own != null && fleet != null, "his task force in a sector of a fleet");
        Assert.True(sim.Admiralty.InHisArea("blue", Label(sim, own)), "his own sector");
        Assert.True(sim.Admiralty.InHisArea("red", new GeoPoint(-40, 100)), "another side's orders: no rule");
        CommandNode sibling = tree.SectorsOf(fleet).First(s => s.Id != own.Id && GeoPoint.DistanceNm(Label(sim, s), desron.Position) > Admiralty.NearNm);
        Assert.True(!sim.Admiralty.InHisArea("blue", Label(sim, sibling)), $"another sector of his fleet, {GeoPoint.DistanceNm(Label(sim, sibling), desron.Position):0} nm off");
        var order = new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.Intercept, Area = Label(sim, sibling), AreaNm = 20, DurationHours = 240 };
        Assert.True(!sim.Admiralty.Fits(order), "an order there is not his");
        // ((Rescue exempt: saving lives comes first) A crew in the water there is his to save all the same, by
        // who can be there in time alone; and outside his fleet's area too.
        var rescue = new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.Rescue, Area = Label(sim, sibling), AreaNm = 20, OfferLapses = sim.State.Now.AddHours(72) };
        Assert.True(sim.Admiralty.RescueReach(rescue).Count > 0 && sim.Admiralty.Fits(rescue), $"a rescue there is his ({sim.Admiralty.RescueReach(rescue).Count} in reach)");
        CommandNode abroad = tree.SectorsOf(tree.Fleets.First(f => f.Id != fleet.Id)).OrderBy(s => GeoPoint.DistanceNm(Label(sim, s), desron.Position)).First();
        var far = new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.Rescue, Area = Label(sim, abroad), AreaNm = 20, OfferLapses = sim.State.Now.AddHours(72) };
        Assert.True(!sim.Admiralty.InHisArea("blue", far.Area) && sim.Admiralty.Fits(far) == (sim.Admiralty.RescueReach(far).Count > 0), "another fleet's waters: by his reach alone");
        rescue.OfferLapses = sim.State.Now.AddMinutes(30);
        Assert.True(!sim.Admiralty.Fits(rescue), "no rescue he can't reach in time");
        GeoPoint was = desron.Position;
        desron.Position = GeoPoint.Offset(Label(sim, sibling), 0, 100);
        Assert.True(sim.Admiralty.InHisArea("blue", Label(sim, sibling)), "within 300 nm of his group, in his fleet's area");
        CommandNode foreign = tree.SectorsOf(tree.Fleets.First(f => f.Id != fleet.Id)).First();
        desron.Position = GeoPoint.Offset(Label(sim, foreign), 0, 50);
        Assert.True(!sim.Admiralty.InHisArea("blue", Label(sim, foreign)), "never outside his fleet's area, his group there or not");
        desron.Position = was;

        // A sector's commander: his sector, not the next one, his groups near or not.
        Post(sim, own, 2);
        desron.Position = GeoPoint.Offset(Label(sim, sibling), 0, 100);
        Assert.True(sim.Admiralty.InHisArea("blue", Label(sim, own)) && !sim.Admiralty.InHisArea("blue", Label(sim, sibling)), "a sector's post: its sector");
        desron.Position = was;
        // A fleet's: its sectors, not another fleet's.
        Post(sim, fleet, 3);
        Assert.True(sim.Admiralty.InHisArea("blue", Label(sim, sibling)) && !sim.Admiralty.InHisArea("blue", Label(sim, foreign)), "a fleet's post: its area");
        // The theatre's: anywhere.
        Post(sim, tree.Root, 4);
        Assert.True(sim.Admiralty.InHisArea("blue", Label(sim, foreign)), "the theatre's post: anywhere");
        // Off (the older tests): no rule.
        Post(sim, post, 0);
        Admiralty.AreaRule = false;
        Assert.True(sim.Admiralty.InHisArea("blue", Label(sim, foreign)), "the rule off");
    });

    // (1.0.1, a player: "Hunt the submarine 757 nm from Port Moresby", 2,200 nm from his command) A place in no sector is no longer
    // anywhere: a task force's post is sent there only within 300 nm of his group; 2,000 nm off, refused (an order there does not fit); a
    // fleet's post the same. (The shipped maps put every pixel in a sector, so the test clears a patch of the map 2,000 nm off for itself and
    // puts it back.)
    public static void APlaceInNoSectorIsHisOnlyNearHisGroups() => WithRules(() =>
    {
        var (sim, desron) = World();
        CommandTree tree = sim.State.Command;
        GeoPoint start = desron.Position;
        SectorMap map = sim.State.Sectors;
        GeoPoint at = default;
        int row0 = -1, col0 = -1;
        for (double b = 0; b < 360 && row0 < 0; b += 15)
        {
            GeoPoint p = GeoPoint.Offset(start, b, 2000);
            int col = (int)Math.Floor((p.Lon + 180) / SectorMap.PixelDeg) - map.Col0, row = (int)Math.Floor((90 - p.Lat) / SectorMap.PixelDeg) - map.Row0;
            if (row >= 2 && col >= 2 && row < map.Rows - 2 && col < map.Cols - 2)
            {
                at = p;
                (row0, col0) = (row, col);
            }
        }
        Assert.True(row0 >= 0, "(a place 2,000 nm off inside the map's window)");
        var kept = new Dictionary<int, byte>();
        for (int r = row0 - 2; r <= row0 + 2; r++)
            for (int c = col0 - 2; c <= col0 + 2; c++)
            {
                kept[r * map.Cols + c] = map.Raster[r * map.Cols + c];
                map.Raster[r * map.Cols + c] = 0;
            }
        try
        {
            Assert.True(map.SectorAt(at) == null, "(in no sector now)");
            Assert.True(!sim.Admiralty.InHisArea("blue", at), $"{GeoPoint.DistanceNm(at, desron.Position):0} nm from his group, in no sector: not his");
            var order = new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.HuntSubmarine, Area = at, AreaNm = 30, DurationHours = 24 * 30 };
            Assert.True(!sim.Admiralty.Fits(order), "an order there does not fit");
            desron.Position = GeoPoint.Offset(at, 90, 200);
            Assert.True(sim.Admiralty.InHisArea("blue", at), "200 nm from his group: his");
            Post(sim, tree.FleetOf(tree.NodeOf(desron.Id)), 3);
            Assert.True(sim.Admiralty.InHisArea("blue", at), "a fleet's post, its group 200 nm off: his");
            desron.Position = start;
            Assert.True(!sim.Admiralty.InHisArea("blue", at) || sim.State.TaskForces.Any(t => Career.Commands(sim.State, t) && GeoPoint.DistanceNm(t.Position, at) <= Admiralty.NearNm),
                        "a fleet's post with none of its groups near: not his");
        }
        finally
        {
            foreach (var pixel in kept)
                map.Raster[pixel.Key] = pixel.Value;
        }
    });

    // (1.0.1: posts below a sector, an order in his own sector also within 500 nm of a group of his; outside it as before,
    // the order may lie slightly outside the sector, or the sector would feel like a prison) A task force in the Coral and Tasman Seas, a
    // huge sector: a place in it some 2,000 nm off refused (an order there does not fit); one 350-480 nm off allowed (beyond the old 300);
    // one 200-280 nm away in another sector of his fleet allowed.
    public static void InHisOwnSectorAnOrderIsWithin500Nm() => WithRules(() =>
    {
        var (sim, desron) = World();
        CommandTree tree = sim.State.Command;
        SectorMap map = sim.State.Sectors;
        CommandNode own = tree.SectorNode("coral_tasman");
        Assert.True(own != null && tree.FleetOf(own) is CommandNode, "(the Coral and Tasman Seas, a sector of a fleet)");
        CommandNode fleet = tree.FleetOf(own);
        var inOwn = new List<GeoPoint>();
        var inFleet = new List<GeoPoint>();
        for (int row = 0; row < map.Rows; row += 10)
            for (int col = 0; col < map.Cols; col += 10)
            {
                GeoPoint p = map.Centre(row, col);
                // (The sector map's sea pixels: the test world's own nav grid is the fixture's.)
                if (!SectorMap.IsSea(map.At(row, col)) || !(tree.SectorAt(sim.State, p) is CommandNode s))
                    continue;
                if (s == own)
                    inOwn.Add(p);
                else if (tree.FleetOf(s) == fleet)
                    inFleet.Add(p);
            }
        bool Within(GeoPoint a, IEnumerable<GeoPoint> those, double least, double most) => those.Any(b => GeoPoint.DistanceNm(a, b) is double d && d >= least && d <= most);
        GeoPoint at = inOwn.FirstOrDefault(p => Within(p, inFleet, 200, 280) && Within(p, inOwn, 1800, 2400) && Within(p, inOwn, 350, 480));
        Assert.True(at.Lat != 0 || at.Lon != 0, $"(a place in it with the others about: {inOwn.Count} in it, {inFleet.Count} in the fleet's others)");
        GeoPoint far = inOwn.First(b => GeoPoint.DistanceNm(at, b) is double d && d >= 1800 && d <= 2400);
        GeoPoint mid = inOwn.First(b => GeoPoint.DistanceNm(at, b) is double d && d >= 350 && d <= 480);
        GeoPoint edge = inFleet.First(b => GeoPoint.DistanceNm(at, b) is double d && d >= 200 && d <= 280);
        Assert.True(tree.AssignToSector(sim.State, desron.Id, own.SectorId) == null, "(DESRON 15 under it)");
        desron.Position = at;
        tree.Sync(sim.State);
        Assert.True(tree.SectorOf(tree.PlayerNode)?.Id == own.Id && tree.PlayerNode.Level == CommandLevel.TaskForce, "(his task force's post in it)");
        Assert.True(!sim.Admiralty.InHisArea("blue", far), $"in his sector, {GeoPoint.DistanceNm(at, far):0} nm off: not his");
        var order = new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.HuntSubmarine, Area = far, AreaNm = 30, DurationHours = 24 * 30 };
        Assert.True(!sim.Admiralty.Fits(order), "an order there does not fit");
        Assert.True(sim.Admiralty.InHisArea("blue", mid), $"in his sector, {GeoPoint.DistanceNm(at, mid):0} nm off: his");
        Assert.True(sim.Admiralty.InHisArea("blue", edge), $"outside it in his fleet's area, {GeoPoint.DistanceNm(at, edge):0} nm off: his");
        var rescue = new AdmiraltyOrder { SideId = "blue", Kind = OrderKind.Rescue, Area = far, AreaNm = 20, OfferLapses = sim.State.Now.AddHours(24 * 30) };
        Assert.True(sim.Admiralty.Fits(rescue) == (sim.Admiralty.RescueReach(rescue).Count > 0), "a rescue: by his reach alone, as before");
    });

    // (1.0 playtest: the player "getting raid supply lane 90% of the time") A raid on the enemy's lanes is held to his area as
    // every other order (it went out with no Fits): a sector's commander with DESRON 15 on an enemy lane outside his sector is not sent
    // there; with the rule off, as before, he is.
    public static void ALaneRaidIsSentOnlyInsideHisArea() => WithRules(() =>
    {
        System.Reflection.MethodInfo offer = typeof(Admiralty).GetMethod("OfferLaneRaid", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.True(offer != null, "(Admiralty.OfferLaneRaid)");
        // His sector's post, DESRON 15 (his) put on the first red lane into a red port (not a depot) that lies outside his sector.
        (CampaignSim Sim, AdmiraltyOrder Raid) Offered(string laneKey, string segmentId)
        {
            var (sim, desron) = World(redDepot: true);
            Post(sim, sim.State.Command.SectorOf(sim.State.Command.NodeOf(desron.Id)), 2);
            LaneSegment segment = sim.Lanes.Network.Lanes.Single(l => l.Key == laneKey).Segments.Single(s => s.Id == segmentId);
            desron.Position = segment.NearestPoint(segment.Mid);
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            offer.Invoke(sim.Admiralty, new object[] { "blue" });
            return (sim, sim.Admiralty.Standing.SingleOrDefault(o => o.Kind == OrderKind.Interdict && o.OnLanes));
        }
        var (world, group) = World(redDepot: true);
        Post(world, world.State.Command.SectorOf(world.State.Command.NodeOf(group.Id)), 2);
        (SupplyLane Lane, LaneSegment Segment) outside = world.Lanes.Network.Lanes
            .Where(l => l.SideId == "red" && world.State.Base(l.ToId) is BaseDefinition b && !world.State.IsDepot(b) && world.State.OwnerOf(b.id) == "red")
            .SelectMany(l => l.Segments.Select(s => (Lane: l, Segment: s)))
            .FirstOrDefault(x => !world.Admiralty.InHisArea("blue", x.Segment.NearestPoint(x.Segment.Mid)));
        Assert.True(outside.Lane != null, "(a red lane outside his sector)");

        Admiralty.AreaRule = false;
        var (before, raid) = Offered(outside.Lane.Key, outside.Segment.Id);
        Admiralty.AreaRule = true;
        Assert.True(raid != null && !before.Admiralty.InHisArea("blue", raid.Area), $"the rule off: the nearest lane's raid, outside his sector ({raid?.Title})");

        var (after, held) = Offered(outside.Lane.Key, outside.Segment.Id);
        Assert.True(held == null || after.Admiralty.InHisArea("blue", held.Area), $"the rule on: none outside his sector ({held?.Title})");
    });

    // (1.0.1, package 3) A lane raid's reach is the group's fuel at the step it sails: DESRON 15 off a red lane with fuel for
    // half again the way there and back at Standard is offered the raid; at Full (three times the fuel a mile since 1.0.1, Flank gone from the map) it isn't.
    public static void ALaneRaidCountsTheFuelOfHerSpeedStep()
    {
        System.Reflection.MethodInfo offer = typeof(Admiralty).GetMethod("OfferLaneRaid", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        AdmiraltyOrder Offered(SpeedStep step)
        {
            var (sim, desron) = World(redDepot: true);
            List<LaneSegment> red = sim.Lanes.Network.Lanes
                .Where(l => l.SideId == "red" && sim.State.Base(l.ToId) is BaseDefinition b && !sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == "red")
                .OrderBy(l => l.Key, StringComparer.Ordinal).SelectMany(l => l.Segments).ToList();
            LaneSegment first = red[0];
            desron.Position = GeoPoint.Offset(first.NearestPoint(first.Mid), 90, 60);
            double nm = red.Min(s => s.DistanceNm(desron.Position, Admiralty.LaneRaidReachNm));
            foreach (Hull h in desron.Ships)
                if (sim.Catalog.Ship(h.UnitIni) is ShipSpec spec && !spec.Nuclear && spec.EnduranceNm > 0)
                    h.Fuel = Math.Min(1, DynamicCampaignMod.Core.AI.AiTask.PortFuel + 2 * 1.5 * nm / spec.EnduranceNm);
            desron.Telegraph = step;
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            offer.Invoke(sim.Admiralty, new object[] { "blue" });
            return sim.State.AdmiraltyOrders.FirstOrDefault(o => o.Kind == OrderKind.Interdict && o.OnLanes);
        }
        Assert.True(Offered(SpeedStep.Standard) != null, "at Standard: in reach, offered");
        Assert.True(Offered(SpeedStep.Full) == null, "at Full: beyond her fuel, none");
    }

    // (1.0: wait 48 h after a raid ends, for every post) A Captain's raid is under way at once and can't be
    // declined, so nothing was remembered and the raid came straight back as it ended. Now none comes while it runs, nor in the 48 h after it
    // ends, however it ends; then one may.
    public static void ACaptainsNextLaneRaidWaitsAfterTheLastEnds()
    {
        System.Reflection.MethodInfo offer = typeof(Admiralty).GetMethod("OfferLaneRaid", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        Assert.True(offer != null, "(Admiralty.OfferLaneRaid)");
        var (sim, desron) = World(redDepot: true);
        SupplyLane lane = sim.Lanes.Network.Lanes
            .Where(l => l.SideId == "red" && sim.State.Base(l.ToId) is BaseDefinition b && !sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == "red")
            .OrderBy(l => l.Key, StringComparer.Ordinal).FirstOrDefault();
        Assert.True(lane != null, "(a red lane into a red port)");
        desron.Position = lane.Segments[0].NearestPoint(lane.Segments[0].Mid);
        List<AdmiraltyOrder> Raids()
        {
            sim.State.NextAdmiraltyOrder = sim.State.Now;
            offer.Invoke(sim.Admiralty, new object[] { "blue" });
            return sim.State.AdmiraltyOrders.Where(o => Admiralty.LaneRaidAlone(o) && (o.Status == OrderStatus.Offered || o.Status == OrderStatus.Active)).ToList();
        }
        List<AdmiraltyOrder> open = Raids();
        AdmiraltyOrder raid = open.SingleOrDefault();
        Assert.True(raid != null && raid.Status == OrderStatus.Active, $"a Captain's raid, under way at once ({raid?.Status})");
        sim.State.Now = sim.State.Now.AddHours(Admiralty.LaneRaidWaitHours + 12);
        Assert.True(Raids().Count == 1, "none other while it runs");
        raid.Progress = raid.Required;
        sim.State.NextIntelWatch = DateTime.MaxValue;
        sim.Admiralty.Update(0);
        Assert.True(raid.Status != OrderStatus.Active && raid.Status != OrderStatus.Offered, $"ended ({raid.Status})");
        DateTime ended = sim.State.Now;
        Assert.True(sim.State.LaneRaidNext["blue"] == ended.AddHours(Admiralty.LaneRaidWaitHours), "the wait from its end");
        sim.State.Now = ended.AddHours(Admiralty.LaneRaidWaitHours - 1);
        Assert.True(Raids().Count == 0, "none 47 h after it ended");
        sim.State.Now = ended.AddHours(Admiralty.LaneRaidWaitHours);
        Assert.True(Raids().Count == 1, "48 h after: a raid again");
    }

    // (A frigate joining from Sasebo sailed at 1 kn while the task force was moving) Waiting at 1 kn is for a group just ahead of
    // its station on the other's course; far up that course, or off to its side, it sails at its own speed (0: no pace).
    public static void AFollowerFarAheadSailsAtItsOwnSpeed()
    {
        var station = new GeoPoint(22, 121);
        const double Course = 30, Other = 15;
        TaskForce At(double bearing, double nm) => new TaskForce { Position = GeoPoint.Offset(station, bearing, nm) };
        Assert.True(Missions.Pace(At(Course, 800), station, Course, Other) == 0, "800 nm up the other's course: its own speed");
        Assert.True(Missions.Pace(At(Course, Missions.WaitAheadNm + 5), station, Course, Other) == 0, "past the waiting distance: its own speed");
        Assert.True(Missions.Pace(At(Course, 10), station, Course, Other) == 1, "10 nm ahead on the course: it waits for its station");
        Assert.True(Missions.Pace(At(Course + 70, 20), station, Course, Other) == 0, "ahead but well off to the side: its own speed");
        Assert.True(Missions.Pace(At(Course + 180, 20), station, Course, Other) == 0, "behind: its own speed, as before");
        double near = Missions.Pace(At(Course, 1), station, Course, Other);
        Assert.True(near >= 1 && near < Other, $"a mile ahead: a little slower than the other ({near:0.#})");
    }

    // (The AI's patrol points are checked for land or a coast too close) A square patrol off
    // Kyushu's west coast, its east corner over the island: every corner sailed is at sea, in the middle's sea and 10 nm off the coast or
    // more; the open ocean's square is left as it is.
    public static void APatrolsCornersKeepOffTheLand()
    {
        NavGrid nav = TestWorld.Nav;
        var middle = new GeoPoint(32.0, 129.0);
        List<GeoPoint> square = Missions.Orbit(middle, 90, middle);
        Assert.True(square.Any(p => !nav.IsNavigable(p) || nav.CoastDistanceNm(p) < Missions.PatrolCoastNm), "the square as drawn has a corner on or by the land");
        List<GeoPoint> sailed = Missions.SeaCorners(nav, middle, square);
        Assert.True(sailed.Count >= 3 && sailed.All(p => nav.IsNavigable(p) && nav.SameSea(p, middle) && nav.CoastDistanceNm(p) >= Missions.PatrolCoastNm),
                    $"the corners sailed: {string.Join("; ", sailed.Select(p => $"{p.Lat:0.0} {p.Lon:0.0} ({nav.CoastDistanceNm(p):0} nm off)"))}");
        var ocean = new GeoPoint(27.0, 141.0 + 6);
        List<GeoPoint> open = Missions.Orbit(ocean, 90, ocean);
        Assert.True(Missions.SeaCorners(nav, ocean, open).SequenceEqual(open), "the open ocean's square: as it is");
    }

    // (Medals and ribbons had no signature) The pen: the same signer always the same strokes, another signer others; every
    // point inside its box, whatever the name (none, one letter, a long one); the ribbons and lesser medals signed by his superior, the top
    // ones and an ally's by the office.
    public static void ACitationIsSigned()
    {
        string dorsey = PenSignature.Scrawl("RADM Eugene Dorsey", 210, 50);
        Assert.True(dorsey == PenSignature.Scrawl("RADM Eugene Dorsey", 210, 50) && dorsey != PenSignature.Scrawl("RADM Frank Templeton", 210, 50), "one hand a signer");
        foreach (string signer in new[] { "RADM Eugene Dorsey", "", null, "X", "SECRETARY OF THE NAVY usn", "Kapitan 1-go ranga Valentin Tikhomirov-Konstantinovich" })
        {
            string path = PenSignature.Scrawl(signer, 210, 50);
            Assert.True(path.StartsWith("M ") && path.Contains(" C ") && !path.Contains("NaN") && !path.Contains("Infinity"), $"'{signer}': {path}");
            double[] numbers = path.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).Where(t => t != "M" && t != "C")
                .Select(t => double.Parse(t, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            Assert.True(numbers.Length % 2 == 0 && numbers.Length >= 8, $"'{signer}': pairs");
            for (int i = 0; i < numbers.Length; i += 2)
                Assert.True(numbers[i] >= -0.1 && numbers[i] <= 210.1 && numbers[i + 1] >= -0.1 && numbers[i + 1] <= 50.1, $"'{signer}': {numbers[i]:0.#},{numbers[i + 1]:0.#} outside the box");
        }
        AwardBook book = AwardBook.Builtin;
        Assert.True(Awards.SuperiorSigns(book.Award(AwardBook.Ids.CombatAction)) && Awards.SuperiorSigns(book.Award(AwardBook.Ids.BronzeStar))
                    && Awards.SuperiorSigns(book.Award(AwardBook.Ids.MeritoriousUnit)) && Awards.SuperiorSigns(book.Award(AwardBook.Ids.SeaService)), "the lesser ones: his superior");
        Assert.True(!Awards.SuperiorSigns(book.Award(AwardBook.Ids.NavyCross)) && !Awards.SuperiorSigns(book.Award(AwardBook.Ids.DistinguishedService))
                    && !Awards.SuperiorSigns(book.Award(AwardBook.Ids.SilverStar)) && !Awards.SuperiorSigns(book.Award(AwardBook.Ids.PresidentialUnit))
                    && !Awards.SuperiorSigns(book.Award(AwardBook.AlliedGeneric)), "the top ones and an ally's: the office");
        // Given in Career: his sector's commander's name and office kept on the award.
        var (sim, desron) = World();
        Award ribbon = Awards.Give(sim.State, AwardBook.Ids.CombatAction, "his command's first action", "east of Okinawa", 12);
        Award cross = Awards.Give(sim.State, AwardBook.Ids.NavyCross, "a carrier sunk", "east of Okinawa", 12);
        CommandNode over = Career.SuperiorNode(sim.State);
        bool held = over != null && Commanders.PersonOf(sim.State, over) != null;
        Assert.True(cross.SignedBy == null && (held ? ribbon.SignedBy == Commanders.Title(sim.State, Commanders.PersonOf(sim.State, over)) && ribbon.SignedAs.StartsWith("Commander ") : ribbon.SignedBy == null),
                    $"the ribbon by {ribbon.SignedBy ?? "the office"} ({ribbon.SignedAs}), the cross by {cross.SignedBy ?? "the office"}");
    }

    // (Ranking up in less than a day was too easy) The points earned on day 1, the offer waits for his 3
    // days as Captain; the panels say when; then it comes.
    public static void APromotionWaitsForHisTimeInTheRank() => WithRules(() =>
    {
        var (sim, _) = World();
        CampaignState state = sim.State;
        // ((1.0.4: the fleet fast, the theatre slower) 2 days as Captain, then 3 and 4; 6 and 7 for the theatre ranks, as before.)
        Assert.True(Promotions.DaysInRank(1) == 2 && Promotions.DaysInRank(2) == 3 && Promotions.DaysInRank(3) == 4 && Promotions.DaysInRank(4) == 6 && Promotions.DaysInRank(5) == 7, "2 days as Captain, then 3, 4, 6, 7");
        Promotions.TestGivePoints(state, Awards.PromotionPoints[1]);
        state.Now = state.Definition.start.AddHours(20);
        Promotions.Tick(state, sim.Catalog);
        Assert.True(state.CareerProgress.PendingOffer == null, "the points on day 1: no offer yet");
        string line = Promotions.ProgressLine(state), wait = Promotions.NotBefore(state, 1);
        DateTime earliest = state.Definition.start.AddDays(2);
        Assert.True(wait == $"not before {earliest.Day} {earliest:MMM} (2 days as Captain)" && line.Contains(wait), $"said: {line}");
        state.Now = earliest.AddMinutes(-1);
        Promotions.Tick(state, sim.Catalog);
        Assert.True(state.CareerProgress.PendingOffer == null, "a minute short: still none");
        state.Now = earliest;
        Promotions.Tick(state, sim.Catalog);
        Assert.True(state.CareerProgress.PendingOffer?.Rank == 1 && Promotions.NotBefore(state, 1) == null, "his 2 days served: the offer");
        // The next rank's days count from the promotion.
        state.Service.Events.Add(new ServiceEvent { At = earliest, Kind = "promotion", Text = "Promoted" });
        Assert.True(Promotions.Earliest(state, 2) == earliest.AddDays(3), "then 3 days from the promotion");

        var (other, _) = World();
        GameStart.Apply(other, new StartOptions { PromotionDays = 0, PromotionPoints = 2 });

        for (int rank = 1; rank <= 5; rank++)
        {
            Assert.True(Promotions.DaysInRank(other.State, rank) == 1, $"Rank {rank} expected 1 day");
        }

        other.State.Now = other.State.Definition.start.AddHours(23);
        Promotions.TestGivePoints(other.State, 150);
        Promotions.Tick(other.State, other.Catalog);
        Assert.True(other.State.CareerProgress.PendingOffer is null, "No offer before 24h");
        other.State.Now = other.State.Definition.start.AddHours(24);
        Promotions.Tick(other.State, other.Catalog);
        Assert.True(other.State.CareerProgress.PendingOffer?.Rank == 1, "Offer after 24h in rank");

        var (fresh, _) = World();
        GameStart.Apply(fresh, new StartOptions { PromotionDays = 0, PromotionPoints = 2 });
        fresh.State.Now = fresh.State.Definition.start.AddHours(24);
        Promotions.TestGivePoints(fresh.State, 149);
        Promotions.Tick(fresh.State, fresh.Catalog);
        Assert.True(fresh.State.CareerProgress.PendingOffer is null, "No offer at 149 points");
        Promotions.TestGivePoints(fresh.State, 1);
        Promotions.Tick(fresh.State, fresh.Catalog);
        Assert.True(fresh.State.CareerProgress.PendingOffer?.Rank == 1, "Offer at 150 points");
    });

    // (In Career the income is what is under the player's command plus battle income, not the side's) A
    // Captain's task force holds no base: no daily income; a sector's commander has his sector's bases'; the enemy's and Theatre Commander's
    // are the side's. A battle none of his command fought pays him nothing.
    public static void ThePointsAreHisCommands()
    {
        var (sim, desron) = World();
        CampaignState state = sim.State;
        int side = (int)Math.Round(state.Definition.bases.Where(b => state.OwnerOf(b.id) == "blue").Sum(b => b.income) * state.IncomeFactor("blue"));
        Assert.True(side > 0 && sim.Economy.IncomePerDay("blue") == 0, $"a task force's post: no base, no income ({sim.Economy.IncomePerDay("blue")} of the side's {side})");
        Assert.True(sim.Economy.IncomePerDay("red") > 0, "the enemy's: its side's");
        int before = state.PointsOf("blue");
        state.IncomePaidThrough = state.Now.Date.AddDays(-1);
        sim.Economy.Update();
        Assert.True(state.PointsOf("blue") == before && !state.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith("Daily income")), "a day paid nothing, and nothing said");
        CommandTree tree = state.Command;
        CommandNode post = tree.NodeOf(desron.Id), sector = tree.SectorOf(post);
        Post(sim, sector, 2);
        int his = (int)Math.Round(state.Definition.bases.Where(b => state.OwnerOf(b.id) == "blue" && Career.CommandsBase(state, b.id)).Sum(b => b.income) * state.IncomeFactor("blue"));
        Assert.True(sim.Economy.IncomePerDay("blue") == his && his < side, $"a sector's post: its bases' {his} of the side's {side}");
        Post(sim, tree.Root, 4);
        Assert.True(sim.Economy.IncomePerDay("blue") == side, "the theatre's post: every base");
        Post(sim, post, 0);

        // A battle's pay.
        TaskForce other = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && !Career.Commands(state, t));
        var theirs = new BattlePlan();
        theirs.Units.Add(new BattleUnit { SideId = "blue", TaskForce = other, Kind = BattleUnitKind.Ship });
        var mine = new BattlePlan();
        mine.Units.Add(new BattleUnit { SideId = "blue", TaskForce = other, Kind = BattleUnitKind.Ship });
        mine.Units.Add(new BattleUnit { SideId = "blue", TaskForce = desron, Kind = BattleUnitKind.Ship });
        Assert.True(!Career.Earns(state, "blue", theirs) && Career.Earns(state, "blue", mine), "only a battle his command fought in pays him");
        Assert.True(Career.Earns(state, "red", theirs), "the enemy's side is paid as ever");
        state.Mode = CampaignMode.TheatreCommander;
        Assert.True(Career.Earns(state, "blue", theirs) && sim.Economy.IncomePerDay("blue") == side, "Theatre Commander: the side's, as ever");
    }

    // (1.0.1 package 5: in Career the rewards of the AI under him count too, as points to buy, not promotion
    // points) His post the sector, DESRON 15 left to its commander (Automatic): its battle (an enemy ship sunk) pays him its points as his own
    // battles do (Career.Earns already read his post's whole command) but no award, so no promotion points (Awards.HisOwn; it gave 2 before),
    // and counts in his service record; another fleet's group outside his post fighting alone pays him nothing, nor counts.
    public static void AnAiGroupUnderHisPostPaysHimPoints()
    {
        foreach (bool under in new[] { true, false })
        {
            var (sim, desron) = World();
            CampaignState state = sim.State;
            CommandTree tree = state.Command;
            Post(sim, tree.SectorOf(tree.NodeOf(desron.Id)), 2);
            TaskForce fighting = desron;
            if (under)
                tree.Set(tree.NodeOf(desron.Id), Automation.Automatic);
            else
            {
                fighting = state.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0 && !Career.Commands(state, t));
                if (fighting.AtSea == false)
                    sim.Orders.Sortie(fighting, force: true);
            }
            Assert.True(Career.Commands(state, fighting) == under && (!under || tree.Automatic(fighting.Id)), $"({fighting.Name}: under his post {under}, run by its commander)");
            TaskForce red = state.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
            var engagement = new Engagement { Id = 997, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
            red.Position = GeoPoint.Offset(engagement.Point, 300, 20);
            fighting.Position = GeoPoint.Offset(engagement.Point, 120, 20);
            fighting.Route.Clear();
            var deployment = new Deployment();
            deployment.TaskForces.Add(fighting);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            int points = state.PointsOf("blue"), promotion = Promotions.Points(state), battles = state.Service.Battles, sunk = state.Service.ShipsSunk;
            var destroyed = new HashSet<string>(plan.Units.Where(u => u.TaskForce == red).Take(1).Select(u => u.Tag));
            Assert.True(destroyed.Count == 1 && plan.Units.Any(u => u.TaskForce == fighting), "(the battle: his or theirs, one enemy ship sunk)");
            sim.Battles.Apply(plan, destroyed, 1);
            int paid = state.PointsOf("blue") - points;
            Console.WriteLine($"    {(under ? "under his post" : "outside it")}: +{paid} points, promotion points {promotion} -> {Promotions.Points(state)}");
            Assert.True(under ? paid > 0 : paid == 0, $"{(under ? "under his post: paid" : "outside: nothing")} (+{paid})");
            Assert.True(Promotions.Points(state) == promotion, $"no promotion points from it ({promotion} -> {Promotions.Points(state)})");
            // ((Package 5) His service record counts it all the same: his whole command's battle.)
            Assert.True(under ? state.Service.Battles == battles + 1 && state.Service.ShipsSunk == sunk + 1 : state.Service.Battles == battles,
                        $"{(under ? "under his post: in his record" : "outside: not")} (battles {battles} -> {state.Service.Battles}, sunk {sunk} -> {state.Service.ShipsSunk})");
        }
    }
}
