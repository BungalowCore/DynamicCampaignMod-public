using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G4) Career orders by post (Sim/AdmiraltyCareer): a task force's issued under way from his
// sector's commander, a higher post's offered and refused at a cost; promotion points, not renown; only his command counts; a relief withdraws
// them, a promotion keeps them; the board a fleet's; the war plan the theatre's, orders serving it below; the steps 30 points longer.
internal static class CareerOrdersTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The Admiralty tests' threatened world (Red's flotilla 200 nm off Sasebo, the Admiralty sure of what it learns), with Pacific 1985's fleets,
    // sectors and ranks, a Career game; DESRON 15 at sea, his post unless `post` says otherwise.
    private static (CampaignSim Sim, TaskForce EastSea, TaskForce Desron) World(Action<CampaignDefinition> edit = null)
    {
        var (sim, eastSea) = AdmiraltyTests.Threatened(edit: c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
            edit?.Invoke(c);
        });
        sim.State.Sectors = SectorMap.For(Pacific);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        sim.State.Command.Sync(sim.State);
        Post(sim, sim.State.Command.NodeOf(desron.Id));
        return (sim, eastSea, desron);
    }

    private static void Post(CampaignSim sim, CommandNode node)
    {
        string refused = Career.SetPlayerNode(sim.State, node, tell: false);
        Assert.True(refused == null, refused);
        Promotions.Tick(sim.State, sim.Catalog);
    }

    // Red sends its flotilla at `target` (an enemy AI interception, a contact on the target so that the chase goes on).
    private static void SendAt(CampaignSim sim, TaskForce enemy, TaskForce target)
    {
        sim.State.IntelOf("red").Contacts[target.Id] = new Contact { MoverId = target.Id, Kind = ContactKind.Surface, Position = target.Position, LastSeen = sim.State.Now, Count = target.Ships.Count, Identified = true };
        sim.AI.Memory("red").Tasks.Add(new InterceptTask { Id = sim.State.NextId(), MoverId = enemy.Id, TargetId = target.Id, Why = "test", Since = sim.State.Now });
    }

    private static AdmiraltyOrder OrderOf(CampaignSim sim) =>
        sim.State.AdmiraltyOrders.LastOrDefault(o => o.SideId == "blue" && o.OperationId == 0);

    private static int Points(CampaignSim sim) => Promotions.Points(sim.State);

    // The rules by post: a task force or an air base one order, no refusing; a task group and a sector two, refusing; counters from a sector;
    // the board a fleet's or the theatre's, 1 to 3 operations at once by rank. The steps 90 / 110 / 130 / 150 / 170.
    public static void TheRulesGoByThePost()
    {
        CommandNode Node(CommandLevel level) => new CommandNode { Level = level };
        Assert.True(Admiralty.OrderRoom(Node(CommandLevel.TaskForce)) == 1 && Admiralty.OrderRoom(Node(CommandLevel.Base)) == 1
                    && Admiralty.OrderRoom(Node(CommandLevel.TaskGroup)) == Admiralty.MaxIntelOrders && Admiralty.OrderRoom(Node(CommandLevel.Sector)) == Admiralty.MaxIntelOrders, "room");
        Assert.True(!Admiralty.MayRefuse(Node(CommandLevel.TaskForce)) && !Admiralty.MayRefuse(Node(CommandLevel.Base))
                    && Admiralty.MayRefuse(Node(CommandLevel.TaskGroup)) && Admiralty.MayRefuse(Node(CommandLevel.Fleet)), "refusing from a task group up");
        Assert.True(!Admiralty.TakesCounters(Node(CommandLevel.TaskGroup)) && Admiralty.TakesCounters(Node(CommandLevel.Sector)) && Admiralty.TakesCounters(Node(CommandLevel.Theatre)),
                    "counters from a sector up");
        Assert.True(Admiralty.OperationsAtOnce(Node(CommandLevel.Sector), 2) == 0 && Admiralty.OperationsAtOnce(Node(CommandLevel.Fleet), 3) == 1
                    && Admiralty.OperationsAtOnce(Node(CommandLevel.Theatre), 4) == 2 && Admiralty.OperationsAtOnce(Node(CommandLevel.Theatre), 5) == 3, "the board: 1, 2, 3");
        // (1.0.1: x2 from 150, x2.5 from fleet to theatre, the last x1.2: 150, 300, 600, 1500, 1800; they were 90 / 110 / 130 / 150 / 170.)
        // (1.0.4: fleet command reached relatively fast, then slower to theatre: 75, 100, 125, 1500, 1400.)
        int[] steps = Awards.PromotionPoints.Zip(Awards.PromotionPoints.Skip(1), (a, b) => b - a).ToArray();
        Assert.True(steps.SequenceEqual(new[] { 75, 100, 125, 1500, 1400 }), $"the steps: {string.Join(", ", steps)}");
    }

    // A Captain's order: issued under way from his sector's commander (a fast-forward stop), shown on MISSION in place of the standing order,
    // its paper from his superior to him at his post, its terms in promotion points.
    public static void ACaptainsOrderIsIssuedUnderWayFromHisSuperior()
    {
        var (sim, eastSea, desron) = World();
        CommandNode post = sim.State.Command.PlayerNode;
        string superior = Career.SuperiorName(sim.State);
        CommandNode sector = sim.State.Command.SectorOf(post);
        Assert.True(superior != null && (sector == null || superior.Contains(sector.Commander)), $"his superior: {superior}");
        SendAt(sim, eastSea, desron);
        sim.Admiralty.Update(0.1);
        AdmiraltyOrder order = OrderOf(sim);
        Assert.True(order != null && order.Kind == OrderKind.Intercept && order.Status == OrderStatus.Active && order.Deadline > sim.State.Now, $"under way at once: {order?.Title} {order?.Status}");
        SideMessage told = sim.State.Messages.LastOrDefault(m => m.Text.StartsWith("Orders from"));
        Assert.True(told != null && told.Text.Contains(superior) && told.Stop == FastForwardStop.Career, told?.Text ?? "not told");
        string mission = Career.StandingText(sim.State, post);
        Assert.True(mission != null && mission.StartsWith($"Orders from {superior}: {order.Title}, due"), mission);
        Briefing paper = OrderBriefing.Of(sim, order);
        // (As "RADM K. KATO, COMMANDER SEA OF JAPAN SECTOR" to "CAPT G. GENTRY, TF 71.2", no full stops.)
        Assert.True(paper.From == Career.OrderHeading(sim.State).Value.From.ToUpperInvariant() && (sector == null || paper.From.Contains($"COMMANDER {sector.Commander.ToUpperInvariant()} SECTOR"))
                    && paper.To.EndsWith(post.Commander.ToUpperInvariant()) && !paper.To.Contains("."), $"{paper.From} / {paper.To}");
        string text = string.Join(" ", paper.Sections.SelectMany(s => s.Lines));
        Assert.True(text.Contains("+10 promotion points") && text.Contains("Failed: -10") && !text.Contains("renown") && !text.Contains("Declined"), text);
        Assert.True(sim.Admiralty.Decline(order) != null, "no refusing");
    }

    // A higher post (a sector) gets the order offered: declined, 2 promotion points; another left to lapse, 2 more, on its paper.
    public static void AHigherPostMayRefuseAtACost()
    {
        var (sim, eastSea, desron) = World();
        Post(sim, sim.State.Command.SectorOf(sim.State.Command.NodeOf(desron.Id)));
        Promotions.TestGivePoints(sim.State, 50);
        SendAt(sim, eastSea, desron);
        sim.Admiralty.Update(0.1);
        AdmiraltyOrder order = OrderOf(sim);
        Assert.True(order?.Status == OrderStatus.Offered, $"offered: {order?.Status}");
        string text = string.Join(" ", OrderBriefing.Of(sim, order).Sections.SelectMany(s => s.Lines));
        Assert.True(text.Contains("Declined or left to lapse (12 h): -2") && text.Contains("counts as refused"), text);
        Assert.True(sim.Admiralty.Decline(order) == null && Points(sim) == 48, $"declined: -2 ({Points(sim)})");
        Assert.True(sim.State.Service.Events.Any(e => e.Kind == "order" && e.Points == -2), "a service-log line");

        var (lapse, eastSea2, desron2) = World();
        Post(lapse, lapse.State.Command.SectorOf(lapse.State.Command.NodeOf(desron2.Id)));
        Promotions.TestGivePoints(lapse.State, 50);
        SendAt(lapse, eastSea2, desron2);
        lapse.Admiralty.Update(0.1);
        AdmiraltyOrder offered = OrderOf(lapse);
        offered.OfferLapses = lapse.State.Now;
        lapse.Admiralty.Update(0.1);
        OrderOutcome outcome = lapse.State.Outcomes.LastOrDefault(o => o.OrderId == offered.Id);
        Assert.True(offered.Status == OrderStatus.Lapsed && Points(lapse) == 48 && outcome != null && outcome.Career && outcome.CareerPoints == -2, $"lapsed: {Points(lapse)}");
        string page = string.Join(" ", OutcomePaper.Of(lapse.State, outcome).Sections.SelectMany(s => s.Lines));
        Assert.True(page.Contains("Promotion points: -2 (left unanswered: refused)") && !page.Contains("renown"), page);
    }

    // Done: +10 promotion points and the side's points, no renown; failed: -10.
    public static void DoneAndFailedPayPromotionPointsNotRenown()
    {
        var (sim, eastSea, desron) = World();
        SendAt(sim, eastSea, desron);
        sim.Admiralty.Update(0.1);
        AdmiraltyOrder order = OrderOf(sim);
        int renown = sim.State.RenownOf("blue"), points = sim.State.PointsOf("blue"), before = Points(sim);
        order.Progress = order.Required;
        sim.Admiralty.Update(0.1);
        Assert.True(order.Status == OrderStatus.Completed && Points(sim) == before + 10 && sim.State.RenownOf("blue") == renown && sim.State.PointsOf("blue") == points + order.RewardPoints,
                    $"done: {order.Status}, {Points(sim) - before} promotion points, renown {sim.State.RenownOf("blue") - renown}");

        var (failed, eastSea2, desron2) = World();
        Promotions.TestGivePoints(failed.State, 50);
        SendAt(failed, eastSea2, desron2);
        failed.Admiralty.Update(0.1);
        AdmiraltyOrder late = OrderOf(failed);
        int was = failed.State.RenownOf("blue");
        late.Deadline = failed.State.Now;
        failed.Admiralty.Update(0.1);
        Assert.True(late.Status == OrderStatus.Failed && Points(failed) == 40 && failed.State.RenownOf("blue") == was, $"failed: {late.Status}, {Points(failed)}");
    }

    // Only his command counts: another commander's warships don't hold an area for him; an order decided by its result (a base held, its
    // landing gone) is done only when a group of his took part, else withdrawn at no cost.
    public static void OnlyHisCommandCounts()
    {
        var (sim, _, desron) = World();
        TaskForce other = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count >= 3 && !Career.Commands(sim.State, t)
                                                          && t.Ships.Count(s => !sim.Catalog.IsSubmarine(s.UnitIni)) >= 3);
        GeoPoint point = GeoPoint.Offset(desron.Position, 90, 300);
        sim.Orders.Sortie(other);
        other.Route.Clear();
        other.Position = point;
        var hold = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Barrier, Title = "barrier", Status = OrderStatus.Active, Issued = sim.State.Now,
            Deadline = sim.State.Now.AddDays(4), DurationHours = 96, Area = point, AreaNm = 40, Required = 24,
        };
        sim.State.AdmiraltyOrders.Add(hold);
        Assert.True(sim.Admiralty.HoldingThere(hold) == 0, $"another commander's group holds nothing for him ({other.Name})");
        desron.Position = point;
        Assert.True(sim.Admiralty.HoldingThere(hold) == desron.Ships.Count(s => !sim.Catalog.IsSubmarine(s.UnitIni)) || sim.Admiralty.HoldingThere(hold) > 0, "his own does");
        sim.State.AdmiraltyOrders.Remove(hold);

        foreach (bool part in new[] { false, true })
        {
            var (w, eastSea, mine) = World();
            int before = Points(w);
            var defend = new AdmiraltyOrder
            {
                Id = w.State.NextId(), SideId = "blue", Kind = OrderKind.DefendBase, Title = "defend Sasebo", Status = OrderStatus.Active, Issued = w.State.Now,
                Deadline = w.State.Now.AddDays(4), DurationHours = 96, BaseId = "sasebo", TargetId = eastSea.Id, Area = w.State.Position(w.State.Definition.Base("sasebo")),
                AreaNm = 50, Required = 1, TookPart = part,
            };
            mine.Position = GeoPoint.Offset(defend.Area, 0, 600);
            w.State.AdmiraltyOrders.Add(defend);
            w.State.TaskForces.Remove(eastSea);
            w.Admiralty.Update(0.1);
            Assert.True(part ? defend.Status == OrderStatus.Completed && Points(w) == before + 10 : defend.Status == OrderStatus.Cancelled && Points(w) == before,
                        $"took part {part}: {defend.Status}, {Points(w) - before}");
        }
    }

    // (1.0.1 orders, players: "save Iceland never completes", the Minsk group's order stood with one Krivak left) (a) A counter's first phase
    // counts the landing stopped as soon as the game master's landing is settled beaten or called off, its group still at sea on its way home.
    // (b) A fleet action whose target ships were all sunk by others: withdrawn, nothing lost. (c) Its line names the targets still afloat.
    public static void ALandingStoppedOrTargetsSunkByOthersEndTheOrder()
    {
        foreach (string outcome in new[] { EnemyLanding.Beaten, EnemyLanding.CalledOff, null })
        {
            var (sim, eastSea, _) = World();
            var (task, troops) = AdmiraltyTests.LandAtSasebo(sim, eastSea);
            var stop = new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.DefendBase, Title = "stop the landing at Sasebo", Status = OrderStatus.Active, Issued = sim.State.Now,
                Deadline = sim.State.Now.AddDays(4), DurationHours = 96, BaseId = "sasebo", TargetId = eastSea.Id, Area = sim.State.Position(sim.State.Definition.Base("sasebo")),
                AreaNm = 50, Required = Admiralty.CounterLandingShips, TookPart = true,
            };
            stop.TargetHulls.AddRange(troops.Select(s => s.Id));
            sim.State.AdmiraltyOrders.Add(stop);
            // (Settled as InvasionTask.Keyed does: its record, its task gone, its group sent home and still at sea.)
            sim.AI.Memory("red").Tasks.Remove(task);
            sim.AI.Memory("red").Landings.Add(new EnemyLanding { Key = "test", TargetId = "sasebo", GroupId = eastSea.Id, Outcome = outcome });
            sim.Admiralty.Update(0.1);
            Assert.True(eastSea.AtSea && (outcome != null ? stop.Status == OrderStatus.Completed : stop.Status == OrderStatus.Active),
                        $"{outcome ?? "not settled"}: {stop.Status}");
        }

        var (w, flotilla, _) = World();
        List<Hull> capital = flotilla.Ships.Take(2).ToList();
        Assert.True(flotilla.Ships.Count > 2 && capital.All(s => !string.IsNullOrEmpty(s.Name)), "(the flotilla has more than its two targets, named)");
        var action = new AdmiraltyOrder
        {
            Id = w.State.NextId(), SideId = "blue", Kind = OrderKind.FleetAction, Title = "sink the Luda and the Jiangdong", Status = OrderStatus.Active, Issued = w.State.Now,
            Deadline = w.State.Now.AddDays(5), DurationHours = 120, TargetId = flotilla.Id, Area = flotilla.Position, AreaNm = 60, Required = 2,
        };
        action.TargetHulls.AddRange(capital.Select(s => s.Id));
        w.State.AdmiraltyOrders.Add(action);
        // ((1.0.1 orders) Under the fog, a force never identified: no names, whatever its title (an operation's phase is titled
        // "Operation X phase 1: sink the enemy's capital ships"); an older save's order (TargetsKnown false) the same.)
        w.State.IntelOf("blue").Contacts.Remove(flotilla.Id);
        action.Title = "Operation Test phase 1: sink the enemy's capital ships";
        Assert.True(w.State.Definition.fogOfWar && w.Admiralty.ProgressOf(action) == "0 of 2 capital ships sunk", w.Admiralty.ProgressOf(action));
        action.TargetsKnown = true;
        Assert.True(w.Admiralty.ProgressOf(action) == $"0 of 2 capital ships sunk; to sink: {string.Join(", ", capital.Select(s => Hull.ShortName(s.Name)))}", w.Admiralty.ProgressOf(action));
        flotilla.Ships.Remove(capital[0]);
        Assert.True(w.Admiralty.ProgressOf(action).EndsWith($"; to sink: {Hull.ShortName(capital[1].Name)}"), w.Admiralty.ProgressOf(action));
        int before = Points(w);
        flotilla.Ships.Remove(capital[1]);
        w.Admiralty.Update(0.1);
        Assert.True(action.Status == OrderStatus.Cancelled && Points(w) == before,
                    $"sunk by others: withdrawn, nothing lost ({action.Status}, {Points(w) - before})");
    }

    // (1.0.1 orders) (d) In Career a counter whose hold his post can't man (fewer than HoldWarships warships of his in reach) is offered with the
    // landing to stop alone; with them in reach, both phases.
    public static void ACounterOffersNoHoldHisPostCantMan()
    {
        foreach (bool far in new[] { true, false })
        {
            var (sim, eastSea, desron) = World();
            CommandTree tree = sim.State.Command;
            sim.State.CareerProgress.Rank = 3;
            Post(sim, tree.FleetOf(tree.NodeOf(desron.Id)));
            // (Far: DESRON 15 down to one ship, his other groups a long way off: the landing still in his reach, no hold.)
            if (far)
            {
                foreach (TaskForce mine in sim.State.TaskForces.Where(t => t.SideId == "blue" && t != desron && Career.Commands(sim.State, t)).ToList())
                {
                    sim.Orders.Sortie(mine);
                    mine.Route.Clear();
                    mine.Position = new GeoPoint(-30, 160);
                }
                desron.Ships.RemoveRange(1, desron.Ships.Count - 1);
            }
            AdmiraltyTests.LandAtSasebo(sim, eastSea);
            sim.Advance(sim.State.Now.AddMinutes(1));
            AdmiraltyOperation counter = sim.State.Operations.SingleOrDefault(o => o.Template == OperationTemplate.CounterLanding);
            Assert.True(counter != null, $"{(far ? "none" : "his groups")} in reach: a counter offered");
            List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(counter).ToList();
            Assert.True(far ? phases.Count == 1 && phases[0].TargetHulls.Count > 0 && !counter.Summary.Contains("then hold") : phases.Count == 2,
                        $"{(far ? "none" : "his groups")} in reach: {string.Join(", ", phases.Select(p => p.Title))} / {counter.Summary}");
        }
    }

    // A relief withdraws his orders at no cost; a promotion keeps them.
    public static void ARelieveWithdrawsAPromotionKeeps()
    {
        var (sim, eastSea, desron) = World();
        SendAt(sim, eastSea, desron);
        sim.Admiralty.Update(0.1);
        AdmiraltyOrder order = OrderOf(sim);
        int before = Points(sim);
        Promotions.Relieve(sim.State, sim.Catalog, "test", demote: false);
        sim.Admiralty.Update(0.1);
        Assert.True(order.Status == OrderStatus.Cancelled && Points(sim) == before, $"relieved: {order.Status}");

        var (up, eastSea2, desron2) = World();
        SendAt(up, eastSea2, desron2);
        up.Admiralty.Update(0.1);
        AdmiraltyOrder kept = OrderOf(up);
        Promotions.TestGivePoints(up.State, Awards.PromotionPoints[1]);
        Promotions.Tick(up.State, up.Catalog);
        CareerPaper paper = up.State.CareerProgress.PendingOffer;
        Assert.True(paper != null && Promotions.Choose(up.State, up.Catalog, paper, -1) == null, "promoted");
        up.Admiralty.Update(0.1);
        Assert.True(kept.Status == OrderStatus.Active, $"promoted: {kept.Status}");
    }

    // The board is a fleet's: a sector gets none; a fleet's refused whole costs 5 once.
    public static void TheBoardIsAFleetsAndRefusingItCostsOnce()
    {
        var (sim, _, desron) = World();
        CommandTree tree = sim.State.Command;
        Post(sim, tree.SectorOf(tree.NodeOf(desron.Id)));
        sim.State.NextOperation = sim.State.Now;
        sim.Admiralty.Update(0.1);
        Assert.True(!sim.State.Operations.Any(o => o.SideId == "blue"), "a sector: no board");

        CommandNode fleet = tree.FleetOf(tree.NodeOf(desron.Id));
        sim.State.CareerProgress.Rank = 3;
        Post(sim, fleet);
        Promotions.TestGivePoints(sim.State, 50);
        int before = Points(sim);
        List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard("blue");
        Assert.True(board.Count > 0, "a fleet: a board");
        foreach (AdmiraltyOperation operation in board)
            Assert.True(sim.Admiralty.Decline(operation) == null, "declined");
        Assert.True(Points(sim) == before - 5, $"the board refused: -5 once ({Points(sim) - before})");
    }

    // An air base's post: an enemy group within its strike aircraft's reach fits (aircraft that can hit ships), an area to hold never
    // (holding takes warships).
    public static void AnAirBasePostTakesOrdersItsAircraftReach()
    {
        var (sim, _, _) = World();
        CommandTree tree = sim.State.Command;
        CommandNode field = tree.Nodes.FirstOrDefault(n => n.Level == CommandLevel.Base && !n.Lost
                                                           && sim.State.Squadrons.Any(q => q.BaseId == n.BaseId && q.SideId == "blue" && q.Airframes.Count > 0));
        Assert.True(field != null, "(an air base of ours with squadrons)");
        Post(sim, field);
        GeoPoint near = GeoPoint.Offset(sim.State.Position(sim.State.Base(field.BaseId)), 0, 100);
        AdmiraltyOrder Probe(OrderKind kind) => new AdmiraltyOrder { SideId = "blue", Kind = kind, Area = near, AreaNm = 40, DurationHours = 72, Required = 24 };
        // (This catalogue's fighters carry air-to-air missiles only: no strike on a ship.)
        Squadron squadron = sim.State.Squadrons.First(q => q.BaseId == field.BaseId && q.SideId == "blue");
        squadron.Airframes.RemoveAll(a => sim.Catalog.Aircraft(a.UnitIni) is AircraftSpec s && Ratings.BestAircraft(sim.Catalog, s).Asuw > 0);
        foreach (Squadron other in sim.State.Squadrons.Where(q => q != squadron && q.BaseId == field.BaseId))
            other.Airframes.Clear();
        Assert.True(!sim.Admiralty.Fits(Probe(OrderKind.Intercept)), "fighters only: no strike on an enemy group");
        // (A type with an anti-ship loadout in this catalogue: its bombers.)
        squadron.Airframes.Add(new Airframe { Id = 999001, UnitIni = "test_tu-16" });
        Assert.True(sim.Admiralty.Fits(Probe(OrderKind.Intercept)), "a strike aircraft: an enemy group 100 nm off within reach");
        Assert.True(!sim.Admiralty.Fits(Probe(OrderKind.Barrier)), "an area to hold: never by air");
        Assert.True(Admiralty.OrderRoom(field) == 1 && !Admiralty.MayRefuse(field), "a task force's rules");
    }

    // A board left to lapse costs 5 once, however many operations were on it.
    public static void ABoardLeftToLapseCostsFiveOnce()
    {
        var (sim, _, desron) = World();
        CommandTree tree = sim.State.Command;
        sim.State.CareerProgress.Rank = 3;
        Post(sim, tree.FleetOf(tree.NodeOf(desron.Id)));
        Promotions.TestGivePoints(sim.State, 50);
        List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard("blue");
        Assert.True(board.Count > 0, "(a board)");
        int before = Points(sim);
        board.ForEach(o => o.OfferLapses = sim.State.Now);
        sim.Admiralty.Update(0.1);
        Assert.True(board.All(o => o.Status == OrderStatus.Lapsed) && Points(sim) == before - 5, $"lapsed: {Points(sim) - before} for {board.Count}");
    }

    // A fleet's Amphibious operation needs a landing group of his; his landing taking the port during the blockade phase pays the whole
    // operation (+25), not a withdrawal.
    public static void ALandingTakingThePortEarlyPaysTheOperation()
    {
        var (sim, _, desron) = World(c =>
        {
            c.ground.lift["usn_lha_tarawa"] = 3;
            c.ground.lift["usn_lpd_austin"] = 2;
            c.ground.lift["usn_lst_newport"] = 1;
        });
        CommandTree tree = sim.State.Command;
        TaskForce arg = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        sim.Admiralty.BeachChance = 0;
        sim.State.CareerProgress.Rank = 3;
        Post(sim, tree.FleetOf(tree.NodeOf(desron.Id)));
        Assert.True(Career.Commands(sim.State, arg), "(the ARG in his fleet)");
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.Amphibious);
        Assert.True(operation != null, "(an Amphibious operation)");
        Assert.True(sim.Admiralty.Accept(operation) == null && operation.Status == OrderStatus.Active, "(accepted)");
        AdmiraltyOrder capture = sim.Admiralty.PhasesOf(operation).First(p => p.Kind == OrderKind.CapturePort);
        BaseDefinition port = sim.State.Base(capture.BaseId);
        int before = Points(sim);
        sim.Orders.Sortie(arg);
        arg.Route.Clear();
        arg.Position = GeoPoint.Offset(sim.State.Position(port), 90, 10);
        sim.State.BaseOwner[port.id] = "blue";
        sim.Admiralty.OnCaptured(port, "blue");
        Assert.True(capture.Status == OrderStatus.Completed && operation.Status == OrderStatus.Completed && Points(sim) == before + 25,
                    $"taken early: phase {capture.Status}, operation {operation.Status}, {Points(sim) - before}");

        // With no landing group of his, no Amphibious operation for that port.
        var (none, _, desron2) = World();
        none.Admiralty.BeachChance = 0;
        none.State.CareerProgress.Rank = 3;
        Post(none, none.State.Command.FleetOf(none.State.Command.NodeOf(desron2.Id)));
        none.State.TaskForces.RemoveAll(t => t.SideId == "blue" && none.Admiralty.Landings.Battalions(t) > 0 && Career.Commands(none.State, t));
        Assert.True(none.Admiralty.OfferOperation("blue", OperationTemplate.Amphibious) == null, "no landing group of his: none");
    }

    // (G4b) A start's first order: written title and briefing, under way at once; a hold counts any ship of his (a lone submarine too); an
    // intercept finds the nearest enemy group within its radius, and with none there it is a hold of the area in the staff's words; a defence
    // of a base of ours.
    public static void AStartsFirstOrderIsWrittenAndFilledLive()
    {
        var (sim, eastSea, desron) = World();
        var start = new CareerStartDefinition { id = "test", name = "Test", kind = CareerStartKind.Tf, lat = desron.Position.Lat, lon = desron.Position.Lon };
        start.firstOrder = new FirstOrderDefinition { kind = "hold", title = "Hold the strait", briefing = "Keep a ship there 12 hours.", radiusNm = 40, hours = 12, days = 2 };
        AdmiraltyOrder hold = sim.Admiralty.FirstOrder(start);
        Assert.True(hold != null && hold.Status == OrderStatus.Active && hold.Title == "Hold the strait" && hold.Briefing == "Keep a ship there 12 hours."
                    && hold.HoldShips == 1 && hold.Required == 12 && hold.DurationHours == 48 && GeoPoint.DistanceNm(hold.Area, desron.Position) < 1, $"the hold: {hold?.Title} {hold?.Status}");
        // (It pays the 30 written, not doubled.)
        Assert.True(hold.RewardPoints == Admiralty.FirstOrderPoints && hold.RewardRenown == 0, $"pays {hold.RewardPoints}");
        while (desron.Ships.Count > 1)
            desron.Ships.RemoveAt(desron.Ships.Count - 1);
        Assert.True(sim.Admiralty.HoldingThere(hold) == 1 && sim.Admiralty.ProgressOf(hold).Contains("counts while a ship of yours is there: 1 now"), sim.Admiralty.ProgressOf(hold));
        sim.State.AdmiraltyOrders.Remove(hold);

        start.firstOrder = new FirstOrderDefinition { kind = "intercept", title = "Meet the flotilla", briefing = "It comes.", lat = eastSea.Position.Lat, lon = eastSea.Position.Lon, radiusNm = 50, days = 3 };
        AdmiraltyOrder intercept = sim.Admiralty.FirstOrder(start);
        Assert.True(intercept?.Kind == OrderKind.Intercept && intercept.TargetId == eastSea.Id && intercept.Title == "Meet the flotilla", $"the intercept: {intercept?.Kind}");
        sim.State.AdmiraltyOrders.Remove(intercept);

        start.firstOrder = new FirstOrderDefinition { kind = "intercept", title = "Meet the flotilla", briefing = "It comes.", lat = desron.Position.Lat + 8, lon = desron.Position.Lon, radiusNm = 30 };
        AdmiraltyOrder none = sim.Admiralty.FirstOrder(start);
        Assert.True(none?.Kind == OrderKind.Barrier && none.HoldShips == 1 && none.Title.StartsWith("Hold the waters") && none.Briefing.StartsWith("The staff expected an enemy group there"),
                    $"nothing there: a hold ({none?.Title})");
        sim.State.AdmiraltyOrders.Remove(none);

        start.firstOrder = new FirstOrderDefinition { kind = "defend", @base = "sasebo", title = "Cover Sasebo", briefing = "Guard it.", radiusNm = 50, hours = 24, days = 3 };
        AdmiraltyOrder defend = sim.Admiralty.FirstOrder(start);
        Assert.True(defend?.Kind == OrderKind.DefendBase && defend.TargetId == 0 && defend.BaseId == "sasebo" && defend.HoldShips == 1 && defend.Required == 24, $"the defence: {defend?.Kind}");
    }

    // A promotion declined: his rank and post kept, nothing lost, a line of his record; offered again a step of points later
    // (90 for Rear Admiral (lower half)), not before. A promotion taken late brings no second offer at once: the next a full step on.
    // (1.0.1: x2 from 150, x2.5 from fleet to theatre, the last x1.2: 150 the first step, back at 300; taken late at 500, past Rear Admiral's 450, the
    // next a step of 300 on, at 800; they were 90, 180, 300 + 110 = 410.)
    // (1.0.4: the fleet fast, the theatre slower: 75 the first step, back at 150; taken late at 200, past Rear Admiral at 175, the
    // next a step of 100 on, at 300.)
    public static void ADeclinedPromotionComesBackAStepLater()
    {
        var (sim, _, desron) = World();
        CareerState career = sim.State.CareerProgress;
        CommandNode post = sim.State.Command.PlayerNode;
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Promotions.Tick(sim.State, sim.Catalog);
        CareerPaper paper = career.PendingOffer;
        Assert.True(paper != null && paper.Rank == 1, "(the offer)");
        Assert.True(Promotions.Decline(sim.State, paper) == null && career.PendingOffer == null && career.Rank == 0 && sim.State.Command.PlayerNode == post
                    && Promotions.Points(sim.State) == 75, "declined: rank, post and points kept");
        Assert.True(career.NextOfferAt == 150 && sim.State.Service.Events.Any(e => e.Kind == "declined" && e.Points == 0)
                    && sim.State.Messages.Any(m => m.Text.Contains("HQ will ask again at 150 promotion points")), $"back at 150 ({career.NextOfferAt})");
        Assert.True(Promotions.ProgressLine(sim.State).Contains("at 150 promotion points"), Promotions.ProgressLine(sim.State));
        Promotions.TestGivePoints(sim.State, 74);
        Promotions.Tick(sim.State, sim.Catalog);
        Assert.True(career.PendingOffer == null, "not before");
        Promotions.TestGivePoints(sim.State, 1);
        Promotions.Tick(sim.State, sim.Catalog);
        Assert.True(career.PendingOffer?.Rank == 1, "offered again a step later");

        // Taken late (at 200, past Rear Admiral at 175): one rank, and Rear Admiral waits a step more (200 + 100), not offered at once.
        var (late, _, _) = World();
        Promotions.TestGivePoints(late.State, 200);
        Promotions.Tick(late.State, late.Catalog);
        Assert.True(Promotions.Choose(late.State, late.Catalog, late.State.CareerProgress.PendingOffer, -1) == null && late.State.CareerProgress.Rank == 1, "(taken)");
        Promotions.Tick(late.State, late.Catalog);
        Assert.True(late.State.CareerProgress.PendingOffer == null && late.State.CareerProgress.NextOfferAt == 300, $"no cascade: next at {late.State.CareerProgress.NextOfferAt}");

        // ((1.0.1) Four-figure figures with their thousands separator: the points given, and a decline's "ask again at".)
        string given = Promotions.TestGivePoints(late.State, 1000);
        Assert.True(given.StartsWith("1,000 promotion points given: 1,200 now"), given);
        Promotions.Tick(late.State, late.Catalog);
        CareerPaper offer = late.State.CareerProgress.PendingOffer;
        Assert.True(offer != null && Promotions.Decline(late.State, offer) == null && late.State.CareerProgress.NextOfferAt >= 1000
                    && late.State.Messages.Any(m => m.Text.Contains($"HQ will ask again at {Promotions.Figure(late.State.CareerProgress.NextOfferAt)} promotion points")
                                                    && m.Text.Contains(",")), $"declined at {late.State.CareerProgress.NextOfferAt}");
    }

    // (1.0.1 package 5: the Career panel's and the top bar's figures and bars read the table while the offer waited for
    // NextOfferAt) The bar's span: from his rank's threshold to the next's (0 to 150); a promotion declined at 150, from 150 to 300 (where the
    // line and the offer say); taken late at 500, from 500 to 800, not 150 to 450.
    // (1.0.4: 0 to 75; declined at 75, from 75 to 150; taken late at 200, from 200 to 300.)
    public static void ThePromotionBarShowsTheRealNextFigure()
    {
        var (sim, _, _) = World();
        CareerState career = sim.State.CareerProgress;
        (int From, int Need) Bar(CampaignSim s) => Awards.Next(s.State) is var (next, table) ? Promotions.Bar(s.State, s.State.CareerProgress.Rank, next, table) : (-1, -1);
        Assert.True(Bar(sim) == (0, 75) && Promotions.NeedNow(sim.State, 75) == 75, $"at the start: {Bar(sim)}");
        Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[1]);
        Promotions.Tick(sim.State, sim.Catalog);
        Assert.True(Promotions.Decline(sim.State, career.PendingOffer) == null && career.NextOfferAt == 150, "(declined at 75)");
        Assert.True(Bar(sim) == (75, 150) && Promotions.NeedNow(sim.State, 75) == 150 && Promotions.ProgressLine(sim.State).Contains("at 150 promotion points"),
                    $"declined: {Bar(sim)}, as the line ({Promotions.ProgressLine(sim.State)})");
        var (late, _, _) = World();
        Promotions.TestGivePoints(late.State, 200);
        Promotions.Tick(late.State, late.Catalog);
        Assert.True(Promotions.Choose(late.State, late.Catalog, late.State.CareerProgress.PendingOffer, -1) == null && late.State.CareerProgress.NextOfferAt == 300, "(taken late at 200)");
        Assert.True(Bar(late) == (200, 300), $"taken late: {Bar(late)}");
    }

    // The war plan is the theatre post's: below it, an objective come due brings an order serving it (once), never the capture itself.
    public static void TheWarPlanIsTheTheatresBelowItOrdersServeIt()
    {
        var entry = new WarPlanEntry { side = "blue", target = "fuzhou", name = "Fujian", hours = 0, days = 10, points = 100, renown = 50, penalty = 20 };
        var (sim, _, desron) = World(c => c.warPlan = new List<WarPlanEntry> { entry });
        BaseDefinition fuzhou = sim.State.Definition.Base("fuzhou");
        desron.Position = GeoPoint.Offset(sim.State.Position(fuzhou), 90, 120);
        sim.Admiralty.Update(0.1);
        AdmiraltyOrder order = sim.State.AdmiraltyOrders.LastOrDefault(o => o.SideId == "blue" && o.BaseId == "fuzhou");
        Assert.True(order != null && order.WarPlan == 0 && order.Kind != OrderKind.CapturePort && order.Briefing.StartsWith("The war plan's next objective is Fujian (Fuzhou)."),
                    $"an order serving it: {order?.Title}");
        Assert.True(sim.State.WarPlanSupported.Contains(entry.Key) && !sim.State.WarPlanDealtWith.Contains(entry.Key), "served, not dealt with");

        var (top, _, _) = World(c => c.warPlan = new List<WarPlanEntry> { new WarPlanEntry { side = "blue", target = "fuzhou", name = "Fujian", hours = 0, days = 10, points = 100 } });
        top.State.CareerProgress.Rank = 4;
        Post(top, top.State.Command.Root);
        top.Admiralty.Update(0.1);
        Assert.True(top.State.AdmiraltyOrders.Any(o => o.SideId == "blue" && o.WarPlan != 0 && o.Kind == OrderKind.CapturePort && o.Status == OrderStatus.Offered), "the theatre: the plan itself");
    }

    // A Captain, who can't refuse, is given no order only a group low on fuel or under repair could reach: his
    // task force short of fuel, the enemy flotilla brings no intercept; refuelled, it does.
    public static void ACaptainLowOnFuelGetsNoOrder()
    {
        var (sim, eastSea, desron) = World();
        foreach (Hull ship in desron.Ships)
            ship.Fuel = Admiralty.LowFuel / 2;
        SendAt(sim, eastSea, desron);
        sim.Admiralty.Update(0.1);
        Assert.True(OrderOf(sim) == null, $"low on fuel: no order ({OrderOf(sim)?.Title})");
        var (full, eastSea2, desron2) = World();
        SendAt(full, eastSea2, desron2);
        full.Admiralty.Update(0.1);
        Assert.True(OrderOf(full)?.Kind == OrderKind.Intercept, $"fuelled: the intercept ({OrderOf(full)?.Title})");
    }

    // In Career an order done long ago and pruned adds no renown to the panel's total: it paid none.
    public static void PrunedCareerOrdersCountNoRenown()
    {
        var (sim, _, _) = World();
        System.DateTime old = sim.State.Now.AddDays(-5);
        for (int i = 0; i < Admiralty.KeptEnded + 2; i++)
            sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Intercept, Title = "order", Status = OrderStatus.Completed,
                Offered = old.AddHours(i), OfferLapses = old.AddHours(i + 12), RewardRenown = 30,
            });
        sim.State.AdmiraltyPruned.Next = sim.State.Now;
        sim.Admiralty.Update(0.1);
        AdmiraltyPruned pruned = sim.State.AdmiraltyPruned;
        Assert.True(pruned.Done >= 2 && pruned.Renown == 0, $"pruned {pruned.Done}, renown {pruned.Renown}");
    }
}
