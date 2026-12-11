using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The Admiralty outcome paper (0.25: a panel pops up when an Admiralty order is complete, so the player has feedback
// for completion): every order on its own and operation of the player's that ends done, failed, lapsed or withdrawn queues a paper
// (CampaignState.Outcomes) told as its briefing was (OutcomePaper); an operation's paper comes when the whole operation ends; the
// AI's orders and the player's own refusals get none; papers wait their turn and survive a save.
internal static class OutcomePaperTests
{
    // The test world with the Admiralty's own offers held back (only the orders a test makes).
    private static CampaignSim NewSim(Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(edit);
        sim.State.NextAdmiraltyOrder = DateTime.MaxValue;
        sim.State.NextOperation = DateTime.MaxValue;
        sim.State.NextIntelWatch = DateTime.MaxValue;
        return sim;
    }

    // A barrier order of the player's under way off Sasebo (nothing of ours there: its hours count only as set).
    private static AdmiraltyOrder Barrier(CampaignSim sim, double progress = 0, string title = "barrier test", int operationId = 0, int phase = 0)
    {
        var order = new AdmiraltyOrder
        {
            Id = sim.State.NextId(),
            SideId = sim.State.PlayerSideId,
            Kind = OrderKind.Barrier,
            Title = title,
            Briefing = "Hold the line.",
            Status = operationId == 0 ? OrderStatus.Active : OrderStatus.Pending,
            Offered = sim.State.Now,
            Issued = sim.State.Now,
            DurationHours = 96,
            Deadline = sim.State.Now.AddHours(96),
            Area = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("sasebo")), 180, 400),
            AreaNm = 40,
            Required = 24,
            Progress = progress,
            RewardPoints = 80,
            RewardRenown = 60,
            PenaltyRenown = 20,
            OperationId = operationId,
            Phase = phase,
        };
        sim.State.AdmiraltyOrders.Add(order);
        return order;
    }

    private static void Step(CampaignSim sim) => sim.Advance(sim.State.Now.AddMinutes(1));

    private static string Paper(CampaignSim sim, OrderOutcome outcome) => OutcomePaper.Of(sim.State, outcome).Text();

    // Done: one paper, with the order, why, what it brought; the order's message stays in the feed, routine (no second toast).
    public static void AnOrderDoneQueuesItsPaper()
    {
        CampaignSim sim = NewSim();
        string player = sim.State.PlayerSideId;
        int points = sim.State.PointsOf(player), renown = sim.State.RenownOf(player);
        AdmiraltyOrder order = Barrier(sim, progress: 24);
        Step(sim);
        Assert.True(order.Status == OrderStatus.Completed, $"done: {order.Status}");
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(outcome != null && sim.State.Outcomes.Count == 1 && outcome.OrderId == order.Id && outcome.Status == OrderStatus.Completed, "one paper for it");
        Assert.True(outcome.Points == 80 && outcome.Renown == 60 && sim.State.PointsOf(player) - points >= 80 && sim.State.RenownOf(player) - renown == 60,
                    $"+{outcome.Points} points, +{outcome.Renown} renown");
        Assert.True(outcome.Why == "The barrier held for 24 hours." && outcome.Where is GeoPoint at && GeoPoint.DistanceNm(at, order.Area) < 1, outcome.Why);
        SideMessage told = sim.State.Feed.Single(m => m.Text.StartsWith("Admiralty order done: barrier test"));
        Assert.True(told.Level == MessageLevel.Routine, $"in the feed, routine: {told.Level}");
        string paper = Paper(sim, outcome);
        Assert.True(paper.StartsWith("From: ") && paper.Contains("SUBJ: ORDER CARRIED OUT - BARRIER TEST"), paper);
        Assert.True(paper.Contains("1. (S) ORDER:") && paper.Contains("Barrier test.") && paper.Contains("Under way since "), paper);
        Assert.True(paper.Contains("Carried out. The barrier held for 24 hours.") && paper.Contains("Earned: +80 points, +60 renown."), paper);
        Assert.True(paper.Contains("The Admiralty") && paper.Contains("4. (S) REMARKS:"), paper);
        Assert.True(OutcomePaper.WindowTitle(sim.State, outcome) == "Admiralty" && OutcomePaper.Heading(outcome) == "ORDER CARRIED OUT", OutcomePaper.WindowTitle(sim.State, outcome));
    }

    // Failed at its deadline: where it stood, the renown lost (the rank kept).
    public static void AnOrderFailedSaysWhereItStood()
    {
        CampaignSim sim = NewSim();
        string player = sim.State.PlayerSideId;
        sim.State.Renown[player] = 100;
        AdmiraltyOrder order = Barrier(sim, progress: 10);
        order.Deadline = sim.State.Now;
        Step(sim);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(order.Status == OrderStatus.Failed && outcome?.Status == OrderStatus.Failed, $"failed: {order.Status}");
        Assert.True(outcome.Renown == -20 && outcome.Points == 0 && sim.State.RenownOf(player) == 80, $"{outcome.Renown} renown");
        Assert.True(outcome.Why.StartsWith("Time ran out at ") && outcome.Why.EndsWith("with 10 of 24 h on the barrier."), outcome.Why);
        string paper = Paper(sim, outcome);
        Assert.True(paper.Contains("SUBJ: ORDER FAILED - BARRIER TEST") && paper.Contains("Cost: -20 renown (the rank you hold is kept)."), paper);
        // (With no renown to lose: none lost, said so.)
        sim.Admiralty.Read(outcome);
        sim.State.Renown[player] = 0;
        AdmiraltyOrder again = Barrier(sim, title: "second barrier");
        again.Deadline = sim.State.Now;
        Step(sim);
        Assert.True(Paper(sim, sim.Admiralty.NextOutcome).Contains("Cost: no renown lost"), Paper(sim, sim.Admiralty.NextOutcome));
    }

    // An offer left unanswered lapses with a paper; one the player declines gets none.
    public static void ALapsedOfferHasAPaperADeclinedOneNone()
    {
        CampaignSim sim = NewSim();
        AdmiraltyOrder lapsing = Barrier(sim, title: "lapsing barrier");
        lapsing.Status = OrderStatus.Offered;
        lapsing.OfferLapses = sim.State.Now;
        AdmiraltyOrder declined = Barrier(sim, title: "declined barrier");
        declined.Status = OrderStatus.Offered;
        declined.OfferLapses = sim.State.Now.AddHours(12);
        Assert.True(sim.Admiralty.Decline(declined) == null && declined.Status == OrderStatus.Declined, "declined");
        Step(sim);
        Assert.True(lapsing.Status == OrderStatus.Lapsed && sim.State.Outcomes.Count == 1 && sim.Admiralty.NextOutcome.OrderId == lapsing.Id,
                    $"the lapsed one only: {string.Join(", ", sim.State.Outcomes.Select(o => o.Title))}");
        string paper = Paper(sim, sim.Admiralty.NextOutcome);
        Assert.True(paper.Contains("SUBJ: OFFER LAPSED - LAPSING BARRIER") && paper.Contains("No answer came within the offer's 12 hours.")
                    && paper.Contains("Nothing earned, nothing lost.") && paper.Contains("not answered"), paper);
        Assert.True(!sim.Admiralty.NextOutcome.Moot && paper.Contains("took the silence as a refusal"), "unanswered: not moot");
    }

    // Withdrawn, its object gone through no fault of the player's: neither credit nor penalty.
    public static void AWithdrawnOrderSaysNoFault()
    {
        CampaignSim sim = NewSim();
        var order = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Kind = OrderKind.Intercept, Title = "Intercept the force sent against DESRON 15",
            Status = OrderStatus.Active, Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(3), TargetId = 987654, Required = 2, RewardPoints = 50, RewardRenown = 40, PenaltyRenown = 20,
        };
        sim.State.AdmiraltyOrders.Add(order);
        Step(sim);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(order.Status == OrderStatus.Cancelled && outcome?.Status == OrderStatus.Cancelled && outcome.Points == 0 && outcome.Renown == 0, $"withdrawn: {order.Status}");
        Assert.True(outcome.Where == null, "no place to show");
        string paper = Paper(sim, outcome);
        Assert.True(paper.Contains("SUBJ: ORDER WITHDRAWN - INTERCEPT THE FORCE SENT AGAINST DESRON 15") && paper.Contains("No fault of yours")
                    && paper.Contains("The group it was about is gone"), paper);
    }

    // Several ended in one step wait their turn, oldest first, and a save keeps those not yet read.
    public static void PapersQueueAndSurviveASave()
    {
        CampaignSim sim = NewSim();
        AdmiraltyOrder first = Barrier(sim, progress: 24, title: "first barrier");
        AdmiraltyOrder second = Barrier(sim, progress: 24, title: "second barrier");
        Step(sim);
        Assert.True(sim.State.Outcomes.Count == 2 && sim.Admiralty.NextOutcome.OrderId == first.Id, "both, the first first");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 10, 13), CampaignTime = sim.State.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(loaded.Outcomes.Count == 2 && loaded.Outcomes[0].Title == "first barrier" && loaded.Outcomes[1].Title == "second barrier"
                    && loaded.Outcomes[0].Where != null && loaded.Outcomes[0].Why == "The barrier held for 24 hours.", "read back, in order");
        var reloaded = new CampaignSim(loaded, TestWorld.Nav, new FixedCatalog());
        reloaded.Admiralty.Read(reloaded.Admiralty.NextOutcome);
        Assert.True(reloaded.Admiralty.NextOutcome?.Title == "second barrier", "the second after the first is read");
        reloaded.Admiralty.Read(reloaded.Admiralty.NextOutcome);
        Assert.True(reloaded.Admiralty.NextOutcome == null && reloaded.State.Outcomes.Count == 0, "none left");
    }

    // An operation: a phase done with another to come is a notice, no paper; the last done, one paper for the operation, with each
    // phase, what they earned, its bonus, and the last phase's notice made routine.
    private static AdmiraltyOperation Operation(CampaignSim sim)
    {
        var operation = new AdmiraltyOperation
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Name = "GRANITE", Template = OperationTemplate.SeaControl, Summary = "a test.",
            Status = OrderStatus.Offered, Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(12), BonusPoints = 160, BonusRenown = 120, PenaltyRenown = 40,
        };
        sim.State.Operations.Add(operation);
        for (int p = 1; p <= 2; p++)
            operation.Phases.Add(Barrier(sim, title: $"GRANITE phase {p}: barrier {p}", operationId: operation.Id, phase: p).Id);
        return operation;
    }

    public static void AnOperationHasOnePaperWhenItEnds()
    {
        CampaignSim sim = NewSim();
        AdmiraltyOperation operation = Operation(sim);
        Assert.True(sim.Admiralty.Accept(operation) == null && operation.Status == OrderStatus.Active, "accepted");
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        phases[0].Progress = 24;
        Step(sim);
        Assert.True(phases[0].Status == OrderStatus.Completed && phases[1].Status == OrderStatus.Active && sim.State.Outcomes.Count == 0, "phase 1 done, no paper yet");
        Assert.True(sim.State.Feed.Single(m => m.Text.StartsWith("Admiralty order done: GRANITE phase 1")).Level == MessageLevel.Notice, "phase 1 told as a notice");
        sim.State.Messages.Clear();
        phases[1].Progress = 24;
        Step(sim);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(operation.Status == OrderStatus.Completed && sim.State.Outcomes.Count == 1 && outcome.OperationId == operation.Id && outcome.OrderId == 0, "one paper, the operation's");
        Assert.True(outcome.PhasePoints == 160 && outcome.PhaseRenown == 120 && outcome.Points == 160 && outcome.Renown == 120, $"{outcome.PhasePoints}/{outcome.Points}");
        Assert.True(sim.State.Feed.Single(m => m.Text.StartsWith("Admiralty order done: GRANITE phase 2")).Level == MessageLevel.Routine
                    && sim.State.Feed.Single(m => m.Text.StartsWith("Operation GRANITE accomplished")).Level == MessageLevel.Routine, "the last phase and the operation: feed only");
        Assert.True(!sim.State.Messages.Any(m => m.Level != MessageLevel.Routine && m.Kind == MessageKind.Admiralty), "no Admiralty toast left to show");
        string paper = Paper(sim, outcome);
        Assert.True(paper.Contains("SUBJ: OPERATION ACCOMPLISHED - OPERATION GRANITE") && paper.Contains("Operation GRANITE (sea control).")
                    && paper.Contains("Phase 1, barrier 1: done (+80 points, +60 renown).") && paper.Contains("Phase 2, barrier 2: done (+80 points, +60 renown).")
                    && paper.Contains("Earned in its phases: +160 points, +120 renown.") && paper.Contains("Its bonus: +160 points, +120 renown.")
                    && paper.Contains("Accomplished. All its phases done; the last was barrier 2. The barrier held for 24 hours."), paper);
    }

    // A phase failed fails the operation: its paper says which and why, the penalty, what the phases earned kept.
    public static void AFailedOperationSaysWhichPhase()
    {
        CampaignSim sim = NewSim();
        sim.State.Renown[sim.State.PlayerSideId] = 100;
        AdmiraltyOperation operation = Operation(sim);
        sim.Admiralty.Accept(operation);
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(operation).First();
        phase.Deadline = sim.State.Now;
        Step(sim);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(operation.Status == OrderStatus.Failed && sim.State.Outcomes.Count == 1 && outcome.OperationId == operation.Id, $"failed: {operation.Status}");
        // (The phase's own penalty, 20, then the operation's, 40.)
        Assert.True(outcome.Renown == -40 && sim.State.RenownOf(sim.State.PlayerSideId) == 40, $"{outcome.Renown}, renown {sim.State.RenownOf(sim.State.PlayerSideId)}");
        string paper = Paper(sim, outcome);
        Assert.True(paper.Contains("Failed. Phase 1, barrier 1, failed. Time ran out at") && paper.Contains("Phase 1, barrier 1: failed (-20 renown).") && paper.Contains("Phase 2, barrier 2: withdrawn.")
                    && paper.Contains("Its failure: -40 renown; what its phases earned is kept."), paper);
    }

    // The AI's orders get no paper: a base the AI takes with a capture order of its own (and the player's defence of another base
    // lost) papers the player's alone.
    public static void TheAisOrdersGetNoPaper()
    {
        CampaignSim sim = NewSim();
        string player = sim.State.PlayerSideId;
        string ai = sim.State.Definition.sides.First(s => s.id != player).id;
        BaseDefinition sasebo = sim.State.Definition.Base("sasebo");
        sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = ai, Kind = OrderKind.CapturePort, Title = "the AI's capture", BaseId = sasebo.id, Status = OrderStatus.Active,
            Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(4), Required = 1, RewardPoints = 100, RewardRenown = 100,
        });
        AdmiraltyOrder defence = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = player, Kind = OrderKind.DefendBase, Title = "defend Sasebo", BaseId = sasebo.id, Status = OrderStatus.Active,
            Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(4), Required = 24, RewardPoints = 60, RewardRenown = 50, PenaltyRenown = 25,
            Area = sim.State.Position(sasebo), AreaNm = 50,
        };
        sim.State.AdmiraltyOrders.Add(defence);
        sim.State.BaseOwner[sasebo.id] = ai;
        sim.Admiralty.OnCaptured(sasebo, ai);
        Assert.True(sim.State.Outcomes.Count == 1 && sim.State.Outcomes[0].OrderId == defence.Id && sim.State.Outcomes[0].Status == OrderStatus.Failed,
                    $"the player's defence only: {string.Join(", ", sim.State.Outcomes.Select(o => $"{o.Title} {o.Status}"))}");
        Assert.True(sim.State.Outcomes[0].Why == "Sasebo fell to the enemy.", sim.State.Outcomes[0].Why);
        Assert.True(sim.State.AdmiraltyOrders.First(o => o.SideId == ai).Status == OrderStatus.Active, "the AI's order left alone");
    }

    // A rank reached with an order's renown is on its paper, once (not again on a second paper of the same step).
    public static void APromotionIsOnThePaperOnce()
    {
        CampaignSim sim = NewSim(c => c.ranks[c.sides[0].id] = new List<RankDefinition>
        {
            new RankDefinition { name = "Commander", renown = 0 }, new RankDefinition { name = "Captain", renown = 100 }, new RankDefinition { name = "Commodore", renown = 1000 },
        });
        string player = sim.State.PlayerSideId;
        Assert.True(player == sim.State.Definition.sides[0].id, "(the player's ranks)");
        sim.State.Renown[player] = 50;
        sim.State.Ranks[player] = 0;
        Barrier(sim, progress: 24, title: "first barrier");
        Barrier(sim, progress: 24, title: "second barrier");
        Step(sim);
        Assert.True(sim.State.Outcomes.Count == 2 && sim.State.Outcomes[0].Promotion == "Captain" && sim.State.Outcomes[1].Promotion == null,
                    string.Join(", ", sim.State.Outcomes.Select(o => o.Promotion ?? "none")));
        Assert.True(Paper(sim, sim.State.Outcomes[0]).Contains("Your renown has opened a new Shipyard tier."), Paper(sim, sim.State.Outcomes[0]));
    }

    // Red Tide's war plan: the Main Naval Staff's wording, the plan's objective, what comes next; the order taken while still on offer
    // paid and papered all the same.
    private static CampaignDefinition _red;
    private static NavGrid _redNav;

    private static CampaignSim RedTide()
    {
        _red ??= CampaignDefinition.Load(TestPaths.Campaign("pacific_1985_red_tide"));
        _redNav ??= new NavGrid(Heightmap.Load(_red.bounds, TestPaths.Heightmap), _red.bounds);
        return new CampaignSim(StateFactory.Create(_red, new FixedCatalog()), _redNav, new FixedCatalog());
    }

    public static void TheWarPlanSpeaksAsTheMainNavalStaff()
    {
        CampaignSim sim = RedTide();
        TestWorld.Run(sim, TimeSpan.FromMinutes(1));
        AdmiraltyOrder taiwan = sim.State.AdmiraltyOrders.Single(o => o.WarPlan != 0);
        Assert.True(sim.Admiralty.Accept(taiwan) == null, "accepted");
        sim.Invasions.Capture(_red.Base("tsoying"), "red", new List<GroundUnit>());
        OrderOutcome outcome = sim.State.Outcomes.Single(o => o.OrderId == taiwan.Id);
        Assert.True(outcome.WarPlan && outcome.WarPlanName == "Taiwan" && outcome.Status == OrderStatus.Completed && outcome.Points == taiwan.RewardPoints, $"{outcome.Status}");
        string paper = Paper(sim, outcome);
        Assert.True(paper.Contains("From: MAIN NAVAL STAFF MOSCOW") && paper.Contains("To: COMPACFLT VLADIVOSTOK"), paper);
        Assert.True(paper.Contains("SUBJ: WAR PLAN OBJECTIVE TAKEN - WAR PLAN, TAIWAN: TAKE TSOYING") && paper.Contains("1. (S) WAR PLAN ORDER:"), paper);
        Assert.True(paper.Contains("The Main Naval Staff confirms the war plan's objective Taiwan met: Tsoying is ours. The plan's next objective follows by separate order."), paper);
        Assert.True(OutcomePaper.WindowTitle(sim.State, outcome) == "Main Naval Staff" && OutcomePaper.Heading(outcome) == "OBJECTIVE TAKEN", OutcomePaper.WindowTitle(sim.State, outcome));
        Assert.True(!paper.Contains("Admiralty"), "no Admiralty in the Soviet staff's paper");

        // (White Beach, offered next, taken while still on offer: done and paid, its paper says so.)
        TestWorld.Run(sim, TimeSpan.FromMinutes(10));
        AdmiraltyOrder okinawa = sim.State.AdmiraltyOrders.Single(o => o.WarPlan != 0 && o.BaseId == "white_beach");
        Assert.True(okinawa.Status == OrderStatus.Offered, $"offered: {okinawa.Status}");
        sim.Invasions.Capture(_red.Base("white_beach"), "red", new List<GroundUnit>());
        OrderOutcome taken = sim.State.Outcomes.Single(o => o.OrderId == okinawa.Id);
        Assert.True(taken.Status == OrderStatus.Completed && taken.Why.Contains("taken while the order was still on offer"), taken.Why);
        Assert.True(!Paper(sim, taken).Contains("Under way since"), "never under way: no date it was");
    }

    // A war-plan order failed or lapsed: the plan's own wording (not issued again).
    public static void AWarPlanOrderFailedOrLapsedIsNotIssuedAgain()
    {
        CampaignSim sim = RedTide();
        TestWorld.Run(sim, TimeSpan.FromMinutes(1));
        AdmiraltyOrder taiwan = sim.State.AdmiraltyOrders.Single(o => o.WarPlan != 0);
        taiwan.OfferLapses = sim.State.Now;
        TestWorld.Run(sim, TimeSpan.FromMinutes(1));
        OrderOutcome lapsed = sim.State.Outcomes.Single(o => o.OrderId == taiwan.Id);
        string paper = Paper(sim, lapsed);
        Assert.True(lapsed.Status == OrderStatus.Lapsed && paper.Contains("SUBJ: WAR PLAN ORDER LAPSED") && paper.Contains("The Main Naval Staff had no answer. The plan moves on without it: the order will not be issued again."), paper);
        var failed = new OrderOutcome { Id = 1, SideId = "red", Status = OrderStatus.Failed, Title = "War plan, Taiwan: take Tsoying", WarPlan = true, WarPlanName = "Taiwan", BaseId = "tsoying", Why = "Time ran out.", Renown = -30, At = sim.State.Now };
        paper = Paper(sim, failed);
        Assert.True(paper.Contains("SUBJ: WAR PLAN OBJECTIVE NOT TAKEN") && paper.Contains("The war plan's objective Taiwan was not met in the time set. The order will not be issued again; Tsoying is still ours to take when we can.")
                    && paper.Contains("Cost: -30 renown"), paper);
    }

    // An operation finished by a capture (OnCaptured): the phase under way done with it and the capture, one paper; neither phase's
    // notice nor the operation's comes up as a toast; the paper says the phase cut short wasn't needed.
    public static void AnOperationEndedByACaptureHasOnePaper()
    {
        CampaignSim sim = NewSim();
        string player = sim.State.PlayerSideId;
        BaseDefinition port = sim.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) != null && sim.State.OwnerOf(b.id) != player);
        var operation = new AdmiraltyOperation
        {
            Id = sim.State.NextId(), SideId = player, Name = "ANVIL", Template = OperationTemplate.Amphibious, Summary = "a test.",
            Status = OrderStatus.Offered, Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(12), BonusPoints = 240, BonusRenown = 180, PenaltyRenown = 50,
        };
        sim.State.Operations.Add(operation);
        operation.Phases.Add(Barrier(sim, title: "ANVIL phase 1: blockade it", operationId: operation.Id, phase: 1).Id);
        operation.Phases.Add(Barrier(sim, title: "ANVIL phase 2: hold it", operationId: operation.Id, phase: 2).Id);
        var capture = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = player, Kind = OrderKind.CapturePort, Title = $"ANVIL phase 3: take {port.name}", BaseId = port.id, Status = OrderStatus.Pending,
            OperationId = operation.Id, Phase = 3, DurationHours = 96, Required = 1, RewardPoints = 240, RewardRenown = 160, Area = sim.State.Position(port), AreaNm = 50,
        };
        sim.State.AdmiraltyOrders.Add(capture);
        operation.Phases.Add(capture.Id);
        sim.Admiralty.Accept(operation);
        sim.State.Messages.Clear();
        sim.State.BaseOwner[port.id] = player;
        sim.Admiralty.OnCaptured(port, player);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(operation.Status == OrderStatus.Completed && sim.State.Outcomes.Count == 1 && outcome.OperationId == operation.Id, $"one paper: {operation.Status}");
        Assert.True(outcome.PhasePoints == 80 + 240 && outcome.Points == 240, $"{outcome.PhasePoints} + {outcome.Points}");
        Assert.True(!sim.State.Messages.Any(m => m.Kind == MessageKind.Admiralty && m.Level != MessageLevel.Routine),
                    "no toasts: " + string.Join(" | ", sim.State.Messages.Where(m => m.Level != MessageLevel.Routine).Select(m => m.Text)));
        Assert.True(sim.State.Feed.Any(m => m.Text.StartsWith("Admiralty order done: ANVIL phase 1") && m.Level == MessageLevel.Routine), "phase 1 in the feed, routine");
        string paper = Paper(sim, outcome);
        Assert.True(paper.Contains($"Accomplished. Its object met with 2 of its 3 phases done, the other no longer needed; the last was take {port.name}. {port.name} is taken, our troops ashore.")
                    && paper.Contains("Phase 2, hold it: withdrawn."), paper);
    }

    private static AdmiraltyOrder Cover(CampaignSim sim, TaskForce convoy, int required, int operationId = 0)
    {
        var order = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Kind = OrderKind.CoverConvoy, Title = $"cover {convoy.Name.Split(':')[0]}", TargetId = convoy.Id,
            Status = operationId == 0 ? OrderStatus.Active : OrderStatus.Pending, Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(5), DurationHours = 96,
            Required = required, TargetShips = convoy.Convoy.Merchants(convoy).Count(), RewardPoints = 40, RewardRenown = 30, PenaltyRenown = 15,
            OperationId = operationId, Phase = operationId == 0 ? 0 : 1,
        };
        sim.State.AdmiraltyOrders.Add(order);
        return order;
    }

    private static TaskForce OurConvoy(CampaignSim sim) =>
        sim.Supply.Sail(sim.State.PlayerSideId, sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 9000 });

    // A convoy we cover comes in: done with enough merchants, failed with too few; an enemy convoy we were to raid makes port: its
    // paper says how many were sunk, in good English.
    public static void ConvoyArrivalsHavePapers()
    {
        CampaignSim sim = NewSim();
        TaskForce good = OurConvoy(sim);
        int merchants = good.Convoy.Merchants(good).Count();
        AdmiraltyOrder done = Cover(sim, good, merchants);
        good.PortId = "guam";
        Step(sim);
        OrderOutcome outcome = sim.State.Outcomes.Single(o => o.OrderId == done.Id);
        string name = good.Name.Split(':')[0];
        Assert.True(done.Status == OrderStatus.Completed && outcome.Why == $"{name} came in with {merchants} of its merchants ({merchants} had to arrive).", outcome.Why);

        TaskForce poor = OurConvoy(sim);
        AdmiraltyOrder failed = Cover(sim, poor, poor.Convoy.Merchants(poor).Count() + 1);
        poor.PortId = "guam";
        Step(sim);
        outcome = sim.State.Outcomes.Single(o => o.OrderId == failed.Id);
        Assert.True(failed.Status == OrderStatus.Failed && outcome.Why.Contains("came in with only") && outcome.Why.EndsWith("had to arrive."), outcome.Why);

        TaskForce enemy = sim.Supply.Sail("red", sim.State.Definition.Base("shanghai"), sim.State.Definition.Base("zhoushan"), new BaseStock { ShipFuelT = 3000 });
        var raid = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Kind = OrderKind.Interdict, Title = "raid the convoy", TargetId = enemy.Id, Status = OrderStatus.Active,
            Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(5), Required = 2, Progress = 1, RewardPoints = 50, RewardRenown = 35, PenaltyRenown = 10,
        };
        sim.State.AdmiraltyOrders.Add(raid);
        enemy.PortId = "zhoushan";
        Step(sim);
        outcome = sim.State.Outcomes.Single(o => o.OrderId == raid.Id);
        Assert.True(raid.Status == OrderStatus.Failed && outcome.Why == "The enemy convoy made port, 1 merchant of it sunk on the way (2 asked for).", outcome.Why);
    }

    // An operation's escort phase failing as its convoy comes in unescorted: the "came in unescorted" notice is feed only, as the
    // operation's paper says it.
    public static void AnUnescortedConvoyIsNoToastUnderAPaper()
    {
        CampaignSim sim = NewSim();
        TaskForce convoy = OurConvoy(sim);
        var operation = new AdmiraltyOperation
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Name = "KESTREL", Template = OperationTemplate.ConvoyRun, Summary = "a test.",
            Status = OrderStatus.Offered, Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(12), BonusPoints = 140, BonusRenown = 100, PenaltyRenown = 35,
        };
        sim.State.Operations.Add(operation);
        operation.Phases.Add(Cover(sim, convoy, 1, operation.Id).Id);
        sim.Admiralty.Accept(operation);
        sim.State.Messages.Clear();
        convoy.PortId = "guam";
        Step(sim);
        Assert.True(operation.Status == OrderStatus.Failed && sim.State.Outcomes.Count == 1, $"failed: {operation.Status}");
        SideMessage unescorted = sim.State.Feed.Single(m => m.Text.EndsWith("came in unescorted."));
        Assert.True(unescorted.Level == MessageLevel.Routine && !sim.State.Messages.Any(m => m.Kind == MessageKind.Admiralty && m.Level != MessageLevel.Routine), "feed only");
        Assert.True(sim.Admiralty.NextOutcome.Why.Contains("but unescorted"), sim.Admiralty.NextOutcome.Why);
    }

    // A base we were to defend lost while the order is under way (its owner changed, no capture told: Gone): failed, and why.
    public static void ADefendedBaseLostSaysSo()
    {
        CampaignSim sim = NewSim();
        string player = sim.State.PlayerSideId;
        string ai = sim.State.Definition.sides.First(x => x.id != player).id;
        BaseDefinition sasebo = sim.State.Definition.Base("sasebo");
        var defence = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = player, Kind = OrderKind.DefendBase, Title = "defend Sasebo", BaseId = sasebo.id, Status = OrderStatus.Active,
            Issued = sim.State.Now, Deadline = sim.State.Now.AddDays(2), Required = 24, RewardPoints = 60, RewardRenown = 50, PenaltyRenown = 25, Area = sim.State.Position(sasebo), AreaNm = 50,
        };
        sim.State.AdmiraltyOrders.Add(defence);
        sim.State.BaseOwner[sasebo.id] = ai;
        Step(sim);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(defence.Status == OrderStatus.Failed && outcome?.OrderId == defence.Id && outcome.Why == "Sasebo fell to the enemy.", outcome?.Why);
        Assert.True(Paper(sim, outcome).Contains("SUBJ: ORDER FAILED - DEFEND SASEBO"), Paper(sim, outcome));
    }

    // An offer whose object is gone before it is answered: lapsed, moot, not "taken as a refusal".
    public static void AMootOfferIsNotARefusal()
    {
        CampaignSim sim = NewSim();
        sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Kind = OrderKind.Intercept, Title = "Intercept the force", Status = OrderStatus.Offered,
            Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(12), TargetId = 987654, Required = 2, RewardPoints = 50, RewardRenown = 40,
        });
        Step(sim);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        string paper = Paper(sim, outcome);
        Assert.True(outcome.Moot && paper.Contains("What it was about was gone before an answer came.") && paper.Contains("Nothing is held against you")
                    && !paper.Contains("refusal"), paper);
    }

    // An operation on offer whose phase's object is gone lapses moot too (EndOperation's flag, not its reason's words).
    public static void AMootOperationOfferIsNotARefusal()
    {
        CampaignSim sim = NewSim();
        var operation = new AdmiraltyOperation
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Name = "TRIDENT", Template = OperationTemplate.FleetAction, Summary = "a test.",
            Status = OrderStatus.Offered, Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(12), BonusPoints = 240, BonusRenown = 200, PenaltyRenown = 50,
        };
        sim.State.Operations.Add(operation);
        var shadow = new AdmiraltyOrder
        {
            Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, Kind = OrderKind.Shadow, Title = "TRIDENT phase 1: locate and shadow the force", Status = OrderStatus.Pending,
            OperationId = operation.Id, Phase = 1, TargetId = 987654, Required = 6, DurationHours = 72, RewardPoints = 70, RewardRenown = 60,
        };
        sim.State.AdmiraltyOrders.Add(shadow);
        operation.Phases.Add(shadow.Id);
        Step(sim);
        OrderOutcome outcome = sim.Admiralty.NextOutcome;
        Assert.True(operation.Status == OrderStatus.Lapsed && outcome?.OperationId == operation.Id && outcome.Moot, $"{operation.Status}, moot {outcome?.Moot}");
        Assert.True(Paper(sim, outcome).Contains("Nothing is held against you"), Paper(sim, outcome));
    }

    // A failed order that cost no renown (none to lose) says nothing of renown lost in its remark.
    public static void AFailureWithoutLossDoesntClaimOne()
    {
        CampaignSim sim = NewSim();
        sim.State.Renown[sim.State.PlayerSideId] = 0;
        AdmiraltyOrder order = Barrier(sim, progress: 3);
        order.Deadline = sim.State.Now;
        Step(sim);
        string paper = Paper(sim, sim.Admiralty.NextOutcome);
        Assert.True(paper.Contains("Cost: no renown lost") && !paper.Contains("renown lost stands"), paper);
    }

    // The step that ends an order ends the frame (CampaignSim.Run): the game pauses on it, the clock where the order ended.
    public static void TheFrameEndsOnTheStepThatEndsAnOrder()
    {
        CampaignSim sim = NewSim();
        Barrier(sim, progress: 24);
        DateTime start = sim.State.Now;
        int steps = sim.Run(20 * CampaignSim.MaxStepSeconds);
        Assert.True(steps == 1 && sim.State.Outcomes.Count == 1 && (sim.State.Now - start).TotalSeconds <= CampaignSim.MaxStepSeconds + 1,
                    $"{steps} steps, {(sim.State.Now - start).TotalMinutes:0.#} min");
    }

    // Quiet: a notice not yet shown made routine takes its count off the unread badge (never below what was read); one shown already
    // (gone from Messages) or routine is left alone.
    public static void QuietKeepsTheBadgeRight()
    {
        CampaignState state = NewSim().State;
        state.Messages.Clear();
        int notable = state.FeedNotable;
        SideMessage told = state.Tell(state.PlayerSideId, "a notice", MessageKind.Admiralty);
        Assert.True(state.FeedNotable == notable + 1, "counted");
        state.FeedSeen = state.FeedNotable;
        state.Quiet(told);
        Assert.True(told.Level == MessageLevel.Routine && state.FeedNotable == notable && state.FeedSeen == notable, $"{state.FeedNotable}/{state.FeedSeen}");
        state.Quiet(told);
        Assert.True(state.FeedNotable == notable, "once");
        SideMessage shown = state.Tell(state.PlayerSideId, "shown already", MessageKind.Admiralty);
        state.Messages.Clear();
        state.Quiet(shown);
        Assert.True(shown.Level == MessageLevel.Notice && state.FeedNotable == notable + 1, "a shown notice left alone");
        state.Quiet(null);
    }
}
