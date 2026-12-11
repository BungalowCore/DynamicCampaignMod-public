using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// The Admiralty (0.17 rework): orders driven by what it learns of the enemy's moves, and operations in phases.
internal static class AdmiraltyTests
{
    // The test world under the fog of war with Red's East Sea Fleet flotilla at sea 200 nm from Sasebo, nothing else of
    // Red's at sea, Red's planning frozen; the Admiralty free to offer at once, every source certain to learn, never wrong
    // (`sure`).
    internal static (CampaignSim Sim, TaskForce EastSea) Threatened(bool sure = true, bool fog = true, System.Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fogOfWar = fog;
            c.ground.lift["wp_bdk_ropucha"] = 2;
            edit?.Invoke(c);
        });
        TaskForce eastSea = sim.State.TaskForces.First(t => t.Name == "East Sea Fleet Destroyer Flotilla");
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t != eastSea && t.AtSea);
        sim.Orders.Sortie(eastSea);
        eastSea.Position = GeoPoint.Offset(sim.State.Position(sim.State.Definition.Base("sasebo")), 250, 200);
        eastSea.Route.Clear();
        eastSea.SailedAt = sim.State.Now.AddDays(-1);
        SideAiState red = sim.AI.Memory("red");
        red.NextPlan = System.DateTime.MaxValue;
        red.NextReact = System.DateTime.MaxValue;
        red.Tasks.Clear();
        sim.State.NextAdmiraltyOrder = sim.State.Now;
        sim.State.NextOperation = System.DateTime.MaxValue;
        if (sure)
        {
            sim.Admiralty.IntelChanceScale = 100;
            sim.Admiralty.IntelWrongShare = 0;
        }
        return (sim, eastSea);
    }

    // Red sends a group at one of ours (an enemy AI interception), with a contact on it (else the chase ends at once).
    private static InterceptTask SendAt(CampaignSim sim, TaskForce enemy, TaskForce target)
    {
        sim.State.IntelOf("red").Contacts[target.Id] = new Contact { MoverId = target.Id, Kind = ContactKind.Surface, Position = target.Position, LastSeen = sim.State.Now, Count = target.Ships.Count, Identified = true };
        var task = new InterceptTask { Id = sim.State.NextId(), MoverId = enemy.Id, TargetId = target.Id, Why = "test", Since = sim.State.Now };
        sim.AI.Memory("red").Tasks.Add(task);
        return task;
    }

    private static TaskForce Desron(CampaignSim sim)
    {
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        return desron;
    }

    // Red mounts a landing at Sasebo with the flotilla and three Ropuchas (six battalions, 0.20: a landing ship's lift).
    internal static (InvasionTask Task, System.Collections.Generic.List<Hull> Troops) LandAtSasebo(CampaignSim sim, TaskForce enemy)
    {
        var troops = Enumerable.Range(0, 3).Select(i => new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Name = $"BDK-{i}", Fuel = 1 }).ToList();
        enemy.Ships.AddRange(troops);
        var task = new InvasionTask { Id = sim.State.NextId(), MoverId = enemy.Id, BaseId = "sasebo", Since = sim.State.Now };
        sim.AI.Memory("red").Tasks.Add(task);
        return (task, troops);
    }

    // ((Rework G3) A landing learnt of: the counter-landing operation and its first phase, the Defend order.)
    private static (AdmiraltyOperation Operation, AdmiraltyOrder Stop) Counter(CampaignSim sim)
    {
        AdmiraltyOperation operation = sim.State.Operations.SingleOrDefault(o => o.Template == OperationTemplate.CounterLanding);
        Assert.True(operation != null, $"a counter-landing offered ({string.Join(", ", sim.State.Operations.Select(o => o.Template))})");
        return (operation, sim.Admiralty.PhasesOf(operation).First());
    }

    // ((Rework G3) Its phases, its pay, how it ends: sinking two landing ships is the first phase, holding the base 12 h the second.)
    public static void ACounterSinksTheLandingThenHoldsTheBase()
    {
        var (sim, eastSea) = Threatened();
        var (_, troops) = LandAtSasebo(sim, eastSea);
        // (A fourth landing ship: three carry the AI's battalions exactly, and one lost would turn the landing home.)
        troops.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Name = "BDK-3", Fuel = 1 });
        eastSea.Ships.Add(troops[3]);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, stop) = Counter(sim);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        Assert.True(phases.Count == 2 && stop.Kind == OrderKind.DefendBase && stop.Required == Admiralty.CounterLandingShips && stop.TargetHulls.Count == troops.Count
                    && phases[1].Kind == OrderKind.DefendBase && phases[1].TargetId == 0 && phases[1].Required == 12, $"{string.Join(", ", phases.Select(p => p.Title))}");
        Assert.True(stop.Briefing.StartsWith(stop.IntelReport) && OrderBriefing.TemplateName(operation.Template) == "counter-landing", stop.Briefing);
        Assert.True(sim.Admiralty.Standing.All(o => o.Kind != OrderKind.DefendBase), "no lone order beside it");
        Assert.True(sim.Admiralty.Accept(operation) == null && stop.Status == OrderStatus.Active, "accepted");
        eastSea.Ships.Remove(troops[0]);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(stop.Status == OrderStatus.Active && sim.Admiralty.ProgressOf(stop).StartsWith("1 of 2 landing ships"), sim.Admiralty.ProgressOf(stop));
        eastSea.Ships.Remove(troops[1]);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(stop.Status == OrderStatus.Completed && phases[1].Status == OrderStatus.Active, $"two sunk: hold ({stop.Status}, {phases[1].Status})");
        sim.Admiralty.OnCaptured(sim.State.Definition.Base("sasebo"), "red");
        Assert.True(phases[1].Status == OrderStatus.Failed && operation.Status == OrderStatus.Failed, $"Sasebo lost while held: failed ({operation.Status})");
    }

    // ((Rework G3) Done whole: both phases and the bonus, more than the lone order's 80, and the war will's +5.)
    public static void ACounterDoneWholePaysItsPhasesAndBonus()
    {
        var (sim, eastSea) = Threatened();
        var (_, troops) = LandAtSasebo(sim, eastSea);
        troops.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Name = "BDK-3", Fuel = 1 });
        eastSea.Ships.Add(troops[3]);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, stop) = Counter(sim);
        sim.Admiralty.Accept(operation);
        int points = sim.State.PointsOf("blue");
        eastSea.Ships.Remove(troops[0]);
        eastSea.Ships.Remove(troops[1]);
        sim.Admiralty.Update(0);
        AdmiraltyOrder hold = sim.Admiralty.PhasesOf(operation).Last();
        hold.Progress = hold.Required;
        sim.Admiralty.Update(0);
        Assert.True(operation.Status == OrderStatus.Completed, $"{operation.Status}");
        Assert.True(sim.State.PointsOf("blue") - points == (80 + 30 + 40) * Admiralty.RewardMultiplier, $"paid {sim.State.PointsOf("blue") - points}");
    }

    // ((Rework G3) The landing over while the counter is on offer: lapsed as moot, nothing to pay for on a late accept.)
    public static void ACounterToALandingAlreadyOverLapses()
    {
        var (sim, eastSea) = Threatened();
        var (task, _) = LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, stop) = Counter(sim);
        task.Homeward = true;
        sim.Admiralty.Update(0);
        Assert.True(operation.Status == OrderStatus.Lapsed && stop.Status == OrderStatus.Lapsed, $"moot ({operation.Status}, {stop.Status})");
        Assert.True(sim.Admiralty.Accept(operation) != null, "no late accept");
    }

    // ((Rework G3) The map paused after a battle, no step since: accepting a counter pays nothing for what was done before it.)
    public static void ACounterPaysOnlyForWhatFollowsAccepting()
    {
        var (sim, eastSea) = Threatened();
        var (task, troops) = LandAtSasebo(sim, eastSea);
        for (int i = 3; i < 6; i++)
        {
            troops.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "wp_bdk_ropucha", Name = $"BDK-{i}", Fuel = 1 });
            eastSea.Ships.Add(troops[i]);
        }
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, stop) = Counter(sim);
        eastSea.Ships.Remove(troops[0]);
        eastSea.Ships.Remove(troops[1]);
        Assert.True(sim.Admiralty.Accept(operation) == null, "the landing goes on: accepted");
        sim.Admiralty.Update(0);
        Assert.True(stop.Status == OrderStatus.Active && stop.Progress == 0, $"nothing counted ({stop.Status}, {stop.Progress})");
        task.Homeward = true;
        sim.Admiralty.Update(0);
        Assert.True(stop.Status == OrderStatus.Completed, $"turned home under the order: done ({stop.Status})");
    }

    // ((Rework G3) The map paused after a battle, the landing sunk whole or its base lost: accepting finds it moot, nothing paid or lost.)
    public static void ACounterAcceptedAfterTheLandingIsSunkIsMoot()
    {
        var (sim, eastSea) = Threatened();
        LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, _) = Counter(sim);
        int points = sim.State.PointsOf("blue");
        sim.State.TaskForces.Remove(eastSea);
        Assert.True(sim.Admiralty.Accept(operation) != null && operation.Status == OrderStatus.Lapsed, $"moot ({operation.Status})");
        sim.Admiralty.Update(0);
        Assert.True(sim.State.PointsOf("blue") == points, "nothing paid");
    }

    public static void ACounterAcceptedAfterTheBaseFellIsMoot()
    {
        var (sim, eastSea) = Threatened();
        LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, _) = Counter(sim);
        int renown = sim.State.RenownOf("blue");
        sim.State.BaseOwner["sasebo"] = "red";
        Assert.True(sim.Admiralty.Accept(operation) != null && operation.Status == OrderStatus.Lapsed, $"moot ({operation.Status})");
        sim.Admiralty.Update(0);
        Assert.True(sim.State.RenownOf("blue") == renown, "nothing lost");
    }

    // ((Rework G3) The same with the landing already turned home: no step since, and accepting finds it moot.)
    public static void ACounterAcceptedAfterTheLandingTurnedBackIsMoot()
    {
        var (sim, eastSea) = Threatened();
        var (task, _) = LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, stop) = Counter(sim);
        int points = sim.State.PointsOf("blue");
        task.Homeward = true;
        Assert.True(sim.Admiralty.Accept(operation) != null && operation.Status == OrderStatus.Lapsed && stop.Status == OrderStatus.Lapsed, $"moot ({operation.Status})");
        Assert.True(sim.State.PointsOf("blue") == points, "nothing paid");
    }

    // ((Rework G3) A counter declined says nothing of the next landing on that base, and a landing stopped for good costs nothing.)
    public static void ACounterDeclinedDoesntHideTheNextLanding()
    {
        var (sim, eastSea) = Threatened();
        LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, _) = Counter(sim);
        int renown = sim.State.RenownOf("blue");
        sim.Admiralty.Decline(operation);
        Assert.True(sim.State.RenownOf("blue") == renown, "declined at no cost");
        TaskForce second = sim.State.TaskForces.First(t => t.SideId == "red" && t != eastSea && t.Convoy == null);
        sim.Orders.Sortie(second);
        LandAtSasebo(sim, second);
        sim.Advance(sim.State.Now.AddMinutes(20));
        Assert.True(sim.State.Operations.Count(o => o.Template == OperationTemplate.CounterLanding && o.Status == OrderStatus.Offered) == 1, "the next landing gets its own");
    }

    // ((Rework G3) A counter stands apart from the board: taking either withdraws nothing of the other, and it sets no cooldown.)
    public static void ACounterStandsApartFromTheBoard()
    {
        var (sim, eastSea) = Threatened();
        AdmiraltyOperation board = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        Assert.True(board != null, "an operation on offer");
        LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (counter, _) = Counter(sim);
        System.DateTime next = sim.State.NextOperation;
        sim.Admiralty.Accept(counter);
        Assert.True(board.Status == OrderStatus.Offered && sim.State.NextOperation == next, $"the board stands ({board.Status})");
        sim.Admiralty.Accept(board);
        Assert.True(counter.Status == OrderStatus.Active, $"taking one on the board leaves it ({counter.Status})");
    }

    // ((Rework G3) A second landing on a base already countered waits for the first; the same landing is weighed once.)
    public static void OneCounterStandsPerBase()
    {
        var (sim, eastSea) = Threatened();
        LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Counter(sim);
        TaskForce second = sim.State.TaskForces.First(t => t.SideId == "red" && t != eastSea && t.Convoy == null);
        sim.Orders.Sortie(second);
        LandAtSasebo(sim, second);
        sim.Advance(sim.State.Now.AddMinutes(20));
        Counter(sim);
    }

    // At least MinSortieShips in the flotilla (a fleet action's target, a sortie).
    private static void Reinforce(CampaignSim sim, TaskForce group)
    {
        while (group.Ships.Count < Admiralty.MinSortieShips)
            group.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = group.Ships[0].UnitIni, Name = $"Extra {group.Ships.Count}", Fuel = 1 });
    }

    // Red convoys bound for each of its ports (from Vladivostok).
    private static void RedShipping(CampaignSim sim)
    {
        BaseDefinition depot = sim.State.Definition.Base("vladivostok");
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == "red" && b != depot).ToList())
            sim.Supply.Sail("red", depot, b, new BaseStock { ShipFuelT = 2000 });
    }

    // An enemy force sent at one of our groups, unseen by our sensors: the Admiralty learns of it (from some other source)
    // and proposes intercepting it, with an area the force is really in, and the report.
    public static void UnseenMoveBringsAnOrder()
    {
        var (sim, eastSea) = Threatened();
        TaskForce desron = Desron(sim);
        desron.Position = GeoPoint.Offset(eastSea.Position, 90, 600);
        sim.State.IntelOf("blue").Contacts.Clear();
        SendAt(sim, eastSea, desron);
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder order = sim.Admiralty.Standing.SingleOrDefault();
        Assert.True(order != null && order.Kind == OrderKind.Intercept && order.TargetId == eastSea.Id && order.Status == OrderStatus.Offered, $"an intercept offer ({order?.Kind})");
        Assert.True(order.IntelSource != "our sensors" && order.IntelReport != null && order.Briefing.StartsWith(order.IntelReport), $"from {order.IntelSource}: {order.IntelReport}");
        Assert.True(GeoPoint.DistanceNm(order.Area, eastSea.Position) <= order.AreaNm && order.AreaNm > 20, $"the force within the area ({GeoPoint.DistanceNm(order.Area, eastSea.Position):0} of {order.AreaNm:0} nm)");
        Assert.True(order.Title == "Intercept the force sent against DESRON 15", order.Title);
        Assert.True(Admiralty.CategoryOf(order.Kind) == OrderCategory.Defensive, "defensive");
        Assert.True(sim.State.Messages.Any(m => m.Text.StartsWith("The Admiralty proposes")), "announced");
    }

    // A wrong report puts the force outside the area it gives.
    public static void WrongReportMisplacesTheForce()
    {
        var (sim, eastSea) = Threatened();
        sim.Admiralty.IntelWrongShare = 1;
        TaskForce desron = Desron(sim);
        desron.Position = GeoPoint.Offset(eastSea.Position, 90, 600);
        sim.State.IntelOf("blue").Contacts.Clear();
        SendAt(sim, eastSea, desron);
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder order = sim.Admiralty.Standing.Single();
        Assert.True(GeoPoint.DistanceNm(order.Area, eastSea.Position) > order.AreaNm, $"outside the area ({GeoPoint.DistanceNm(order.Area, eastSea.Position):0} of {order.AreaNm:0} nm)");
    }

    // Not every move is learnt: each is weighed once, the answer seeded by the move; one missed isn't learnt later.
    public static void MovesAreWeighedOnce()
    {
        var (sim, eastSea) = Threatened(sure: false);
        sim.Admiralty.IntelChanceScale = 0;
        SendAt(sim, eastSea, Desron(sim));
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(!sim.Admiralty.Standing.Any() && sim.State.IntelWeighed.Keys.Any(k => k.StartsWith("task:")), "weighed, not learnt");
        sim.Admiralty.IntelChanceScale = 100;
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(!sim.Admiralty.Standing.Any(o => o.TargetId == eastSea.Id && o.Kind == OrderKind.Intercept), "not weighed again");
    }

    // One at a time, IntelEveryHours apart (moves weighed in between come as surprises).
    public static void IntelOrdersAreFewAndSpaced()
    {
        var (sim, eastSea) = Threatened();
        TaskForce desron = Desron(sim);
        SendAt(sim, eastSea, desron);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.Admiralty.Standing.Count() == 1 && sim.State.NextAdmiraltyOrder >= sim.State.Now.AddHours(Admiralty.IntelEveryHours - 0.1), "one, then a wait");
        TaskForce frunze = sim.State.TaskForces.First(t => t.Name == "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Route.Clear();
        SendAt(sim, frunze, desron);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(sim.Admiralty.Standing.Count() == 1, "none during the wait");
    }

    // A landing coming at one of our bases doesn't wait for the interval, nor count against the cap.
    public static void LandingIsUrgent()
    {
        var (sim, eastSea) = Threatened();
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddHours(Admiralty.IntelEveryHours);
        for (int i = 0; i < Admiralty.MaxIntelOrders; i++)
            sim.State.AdmiraltyOrders.Add(new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Barrier, Title = $"Filler {i}", Status = OrderStatus.Offered,
                Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(Admiralty.OfferHours),
            });
        System.DateTime next = sim.State.NextAdmiraltyOrder;
        LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(Counter(sim).Stop.BaseId == "sasebo", "defend Sasebo");
        Assert.True(sim.State.NextAdmiraltyOrder == next, "the interval untouched");
    }

    // Declined, an intelligence order costs nothing.
    public static void DecliningCostsNothing()
    {
        var (sim, eastSea) = Threatened();
        sim.State.Renown["blue"] = 100;
        SendAt(sim, eastSea, Desron(sim));
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder offer = sim.Admiralty.Standing.Single();
        Assert.True(sim.Admiralty.Decline(offer) == null && offer.Status == OrderStatus.Declined, "declined");
        Assert.True(sim.State.RenownOf("blue") == 100 && !sim.Admiralty.Standing.Any(), "no cost, nothing under way");
    }

    // Unanswered (Later), an offer is reminded ReminderHours before it lapses, then lapses at no cost.
    public static void LaterIsRemindedThenLapses()
    {
        var (sim, eastSea) = Threatened();
        SendAt(sim, eastSea, Desron(sim));
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder offer = sim.Admiralty.Standing.Single();
        sim.Advance(sim.State.Now.AddHours(Admiralty.OfferHours - Admiralty.ReminderHours + 0.2));
        Assert.True(offer.Reminded && sim.State.Messages.Any(m => m.Text.StartsWith("The Admiralty awaits an answer")), "reminded");
        sim.Advance(sim.State.Now.AddHours(Admiralty.ReminderHours));
        Assert.True(offer.Status == OrderStatus.Lapsed, $"lapsed ({offer.Status})");
    }

    // Accepted, an intercept is done by sinking its target's ships in battle: points and renown. The battle carries its
    // briefing and an objective on the target.
    public static void SinkingTheTargetCompletesTheOrder()
    {
        var (sim, eastSea) = Threatened(fog: false);
        SendAt(sim, eastSea, Desron(sim));
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder order = sim.Admiralty.Standing.Single();
        Assert.True(sim.Admiralty.Accept(order) == null && order.Status == OrderStatus.Active && order.Deadline == sim.State.Now.AddDays(Admiralty.InterceptDays), "accepted, due in its days");
        TaskForce tarawa = sim.State.TaskForces.First(t => t.Name == "ARG Tarawa");
        sim.Orders.Sortie(tarawa);
        var engagement = new Engagement { Id = 995, Point = new GeoPoint(27.5, 125.0), PlayerSideId = "blue", EnemySideId = "red" };
        eastSea.Position = GeoPoint.Offset(engagement.Point, 300, 60);
        tarawa.Position = GeoPoint.Offset(engagement.Point, 120, 30);
        var deployment = new Deployment();
        deployment.TaskForces.Add(tarawa);
        BattlePlan plan = sim.Battles.Plan(engagement, deployment);
        sim.Admiralty.Brief(plan);
        Assert.True(plan.Briefings.Any(b => b.Contains(order.Title)) && plan.Objectives.Count == 1 && plan.Objectives[0].UnitTags.Count == eastSea.Ships.Count,
            "the battle carries the order's briefing and an objective on the target's ships");
        int points = sim.State.PointsOf("blue");
        var destroyed = new HashSet<string>(plan.Units.Where(u => u.TaskForce == eastSea).Take(order.Required).Select(u => u.Tag));
        sim.Battles.Apply(plan, destroyed, 1);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(order.Status == OrderStatus.Completed, $"completed ({order.Status}, {order.Progress})");
        Assert.True(sim.State.PointsOf("blue") >= points + order.RewardPoints && sim.State.Messages.Any(m => m.Text.StartsWith("Admiralty order done")), "paid, reported");
    }

    // Past the deadline an accepted order fails: renown is lost, but not the rank reached.
    public static void MissedDeadlineCostsRenownNotRank()
    {
        var (sim, eastSea) = Threatened(edit: campaign => campaign.ranks["blue"] = new List<RankDefinition>
        {
            new RankDefinition { name = "Captain", renown = 0 }, new RankDefinition { name = "Commodore", renown = 250 },
        });
        sim.State.Renown["blue"] = 260;
        SendAt(sim, eastSea, Desron(sim));
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.Shipyards.Rank("blue").name == "Commodore", "(a Commodore)");
        AdmiraltyOrder order = sim.Admiralty.Standing.Single();
        sim.Admiralty.Accept(order);
        sim.Advance(sim.State.Now.AddDays(Admiralty.InterceptDays).AddMinutes(1));
        Assert.True(order.Status == OrderStatus.Failed && sim.State.RenownOf("blue") == 260 - order.PenaltyRenown, $"failed ({order.Status}), renown {sim.State.RenownOf("blue")}");
        Assert.True(sim.Shipyards.Rank("blue").name == "Commodore", "still a Commodore");
    }

    // An enemy force sent at one of our convoys: cover it; arriving with enough merchants fulfils the order.
    public static void CoveredConvoyArriving()
    {
        var (sim, eastSea) = Threatened(edit: campaign => campaign.Base("yokosuka").depot = true);
        TaskForce convoy = sim.Supply.Sail("blue", sim.State.Definition.Base("yokosuka"), sim.State.Definition.Base("guam"), new BaseStock { ShipFuelT = 5000 });
        convoy.Position = new GeoPoint(25, 142);
        sim.Orders.SetCourse(convoy, sim.State.Position(sim.State.Definition.Base("guam")), append: false);
        eastSea.Position = GeoPoint.Offset(convoy.Position, 0, 120);
        SendAt(sim, eastSea, convoy);
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder order = sim.Admiralty.Standing.SingleOrDefault();
        Assert.True(order?.Kind == OrderKind.CoverConvoy && order.TargetId == convoy.Id, $"a cover offer ({order?.Kind})");
        // Its area the convoy defended (0.18: the bubble was drawn on the threat), the report the threat, apart. ((Rework A) Where it was as
        // the order was drawn up, before the step's move: a mile and more of a convoy's at 6x in that minute.)
        Assert.True(GeoPoint.DistanceNm(order.Area, convoy.Position) < 1 + Movement.MapKnots(convoy) / 60 && order.AreaNm == Admiralty.DefendedConvoyNm, $"the area on the convoy ({GeoPoint.DistanceNm(order.Area, convoy.Position):0} nm off)");
        Assert.True(order.ThreatNm > 0 && GeoPoint.DistanceNm(order.ThreatArea, eastSea.Position) <= order.ThreatNm, "the threat where the enemy is");
        string briefing = OrderBriefing.Of(sim, order).Text();
        Assert.True(briefing.Contains("Area: along the convoy's route, with it.") && briefing.Contains("Threat reported within"), briefing);
        sim.Admiralty.Accept(order);
        convoy.PortId = "guam";
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(order.Status == OrderStatus.Completed, $"arrived: {order.Status}");
    }

    // A raid on an enemy convoy fails when the convoy gets in first.
    public static void RaidFailsWhenTheConvoyGetsIn()
    {
        var (sim, _) = Threatened();
        TaskForce convoy = sim.Supply.Sail("red", sim.State.Definition.Base("vladivostok"), sim.State.Definition.Base("korsakov"), new BaseStock { ShipFuelT = 2000 });
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder order = sim.Admiralty.Standing.SingleOrDefault(o => o.Kind == OrderKind.Interdict);
        Assert.True(order != null && order.TargetId == convoy.Id && order.Title == "Raid the convoy bound for Korsakov",
            $"a raid offer ({string.Join(", ", sim.Admiralty.Standing.Select(o => o.Title))})");
        Assert.True(Admiralty.CategoryOf(order.Kind) == OrderCategory.Offensive, "offensive");
        sim.Admiralty.Accept(order);
        convoy.PortId = "korsakov";
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(order.Status == OrderStatus.Failed, $"it got in: {order.Status}");
    }

    // An enemy landing coming at one of our bases: defend it. The base taken fails it.
    public static void LandingOnOurBaseIsToBeDefended()
    {
        var (sim, eastSea) = Threatened();
        LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, order) = Counter(sim);
        Assert.True(order?.Kind == OrderKind.DefendBase && order.BaseId == "sasebo" && order.TargetId == eastSea.Id, $"defend Sasebo ({order?.Kind})");
        Assert.True(GeoPoint.DistanceNm(order.Area, sim.State.Position(sim.State.Definition.Base("sasebo"))) < 0.1
                    && order.ThreatNm > 0 && GeoPoint.DistanceNm(order.ThreatArea, eastSea.Position) <= order.ThreatNm, "the area on Sasebo, the threat on the landing force");
        sim.Admiralty.Accept(operation);
        sim.Admiralty.OnCaptured(sim.State.Definition.Base("sasebo"), "red");
        Assert.True(order.Status == OrderStatus.Failed, $"Sasebo taken: failed ({order.Status})");
    }

    // The landing stopped (its landing ships lost), the base still ours: the defence is done.
    public static void LandingStoppedDefendsTheBase()
    {
        var (sim, eastSea) = Threatened();
        var (_, troops) = LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, order) = Counter(sim);
        // (A defence's threat arrow, when the report gives a course, points at what it defends: 0.21.1.)
        Assert.True(order.CourseDeg == null || System.Math.Abs(order.CourseDeg.Value - DynamicCampaignMod.Core.Geo.GeoPoint.BearingDeg(order.ThreatArea, order.Area)) < 0.01,
            $"the arrow at Sasebo ({order.CourseDeg:0}°)");
        sim.Admiralty.Accept(operation);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(order.Status == OrderStatus.Active, $"under way while the troops are aboard ({order.Status})");
        eastSea.Ships.RemoveAll(troops.Contains);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(order.Status == OrderStatus.Completed, $"the landing stopped (its landing ships sunk): done ({order.Status})");
    }

    // ((Rework G1) No Shadow order: not for a group of his sailing, nor as a phase of an operation.)
    public static void NoShadowOrderIsIssued()
    {
        var (sim, eastSea) = Threatened(fog: false);
        eastSea.SailedAt = sim.State.Now;
        Reinforce(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.Admiralty.Standing.All(o => o.Kind != OrderKind.Shadow), $"none for a sortie ({string.Join(", ", sim.Admiralty.Standing.Select(o => o.Kind))})");
        var (fresh, group) = Threatened(fog: false);
        Reinforce(fresh, group);
        AdmiraltyOperation operation = fresh.Admiralty.OfferOperation("blue", OperationTemplate.FleetAction);
        Assert.True(fresh.Admiralty.PhasesOf(operation).All(p => p.Kind != OrderKind.Shadow), "none in a fleet action");
    }

    // ((Rework G1) An older save's Shadow orders as it loads: a lone one withdrawn at no cost and with no paper; one under way as a phase
    // passed over, its operation going on to its next phase.)
    public static void AnOlderSavesShadowOrdersAreRetired()
    {
        var (sim, eastSea) = Threatened(fog: false);
        Reinforce(sim, eastSea);
        sim.State.Renown["blue"] = 100;
        AdmiraltyOperation running = sim.Admiralty.OfferOperation("blue", OperationTemplate.FleetAction);
        AdmiraltyOrder action = sim.Admiralty.PhasesOf(running).Single();
        var shadow = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Shadow, Title = "shadow", OperationId = running.Id, Phase = 1, TargetId = eastSea.Id, Status = OrderStatus.Active };
        sim.State.AdmiraltyOrders.Add(shadow);
        running.Phases.Insert(0, shadow.Id);
        running.Status = OrderStatus.Active;
        action.Status = OrderStatus.Pending;
        var lone = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Shadow, Title = "shadow alone", TargetId = eastSea.Id, Status = OrderStatus.Active };
        sim.State.AdmiraltyOrders.Add(lone);
        sim.Admiralty.ShadowsRetired();
        Assert.True(lone.Status == OrderStatus.Cancelled && shadow.Status == OrderStatus.Cancelled, $"both withdrawn ({lone.Status}, {shadow.Status})");
        Assert.True(running.Status == OrderStatus.Active && action.Status == OrderStatus.Active, $"the operation goes on to its next phase ({running.Status}, {action.Status})");
        Assert.True(sim.State.RenownOf("blue") == 100, "no cost");
        Assert.True(sim.Admiralty.NextOutcome == null, "no paper");
    }

    // A sea control operation raids his shipping only when some is bound for the port.
    public static void SeaControlRaidsOnlyShippingThereIs()
    {
        var (sim, _) = Threatened(edit: RedDepot);
        // ((Rework N4) His shipping is his supply lanes: the raid phase when he has a lane into the port, on the lanes, in tonnes. Several
        // offers, each a port not ordered yet.)
        int raids = 0, bare = 0;
        for (int i = 0; i < 6; i++)
        {
            AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
            if (operation == null)
                break;
            List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
            string port = phases.Last().BaseId;
            bool lane = sim.Lanes.Network.Lanes.Any(l => l.SideId == "red" && l.ToId == port);
            Assert.True(phases.Select(p => p.Kind).SequenceEqual(lane ? new[] { OrderKind.Barrier, OrderKind.Interdict, OrderKind.Blockade } : new[] { OrderKind.Barrier, OrderKind.Blockade }),
                $"{port} ({(lane ? "a lane into it" : "no lane")}): {string.Join(", ", phases.Select(p => p.Kind))}");
            if (lane)
            {
                AdmiraltyOrder raid = phases[1];
                // (1 % of his need, to the hundred; (1.0.3) lowered to 0.25 %.)
                int asked = System.Math.Max(100, (int)(System.Math.Round(0.0025 * sim.Flow.NeedOf("red") / 100) * 100));
                Assert.True(raid.OnLanes && raid.Required == asked && raid.Briefing.Contains("supply lanes"),
                    $"on the lanes, 0.25 % of his need ({raid.Required} t, {asked} asked): {raid.Briefing}");
                raids++;
            }
            else
                bare++;
            System.Console.WriteLine($"    {port}:{string.Join(", ", phases.Select(p => p.Kind))}");
        }
        Assert.True(raids > 0, $"a raid on the lanes offered ({raids} with, {bare} without; red lanes into: "
                               + string.Join(", ", sim.Lanes.Network.LanesOf("red").Select(l => l.ToId)) + "; unreached: " + string.Join(", ", sim.Lanes.Network.Unreached.Where(u => u.SideId == "red")) + ")");
    }

    // (Rework N4) The test campaign's red side has no depot, so no supply lanes: Vladivostok made one (the lanes from it to his bases).
    internal static void RedDepot(CampaignDefinition c) => c.Base("vladivostok").depot = true;

    // (Rework N4) A sea control operation with a raid on his lanes (offered until one has it: a port with a lane into it).
    internal static (AdmiraltyOperation Operation, List<AdmiraltyOrder> Phases) SeaControlWithRaid(CampaignSim sim)
    {
        for (int i = 0; i < 8; i++)
        {
            AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
            if (operation == null)
                break;
            List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
            if (phases.Count == 3)
                return (operation, phases);
            sim.Admiralty.Decline(operation);
        }
        throw new System.Exception("no sea control operation with a raid on the lanes");
    }

    // At most MaxOperations open at a time (0.19: two), the next OperationCooldownHours after an offer; the templates
    // in turn from the counter-offensive (an amphibious operation first, when one fits).
    public static void TwoOperationsAtMost()
    {
        var (sim, _) = Threatened();
        RedShipping(sim);
        for (int i = 0; i < 3; i++)
        {
            sim.State.NextOperation = sim.State.Now;
            sim.Advance(sim.State.Now.AddMinutes(1));
        }
        List<AdmiraltyOperation> open = sim.Admiralty.OpenOperations;
        Assert.True(open.Count == Admiralty.MaxOperations, $"{open.Count} operations offered ({string.Join(", ", open.Select(o => o.Template))})");
        Assert.True(sim.State.Operations.Count(o => o.SideId == "blue") == Admiralty.MaxOperations, "no third while two are open");
        Assert.True(open[0].Template == OperationTemplate.ConvoyRun || open[0].Template == OperationTemplate.SeaControl, $"no landing force: not amphibious ({open[0].Template})");
    }

    // ((Rework G2) A board of offers, different templates, one to choose: taking one withdraws the others and the next board comes after
    // the cooldown; running operations don't fill the board's room until MaxOperations are under way.)
    public static void ABoardOfOffersOneToChoose()
    {
        var (sim, eastSea) = Threatened(fog: false);
        Reinforce(sim, eastSea);
        RedShipping(sim);
        List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard("blue");
        Assert.True(board.Count >= 2 && board.Count <= Admiralty.BoardSize, $"2-3 offers ({board.Count})");
        Assert.True(board.Select(o => o.Template).Distinct().Count() == board.Count, $"each of its own template ({string.Join(", ", board.Select(o => o.Template))})");
        sim.Admiralty.Accept(board[0]);
        Assert.True(board[0].Status == OrderStatus.Active && board.Skip(1).All(o => o.Status == OrderStatus.Declined), "the one chosen under way, the others withdrawn");
        Assert.True(sim.Admiralty.NextOutcome == null, "no paper for those withdrawn");
        Assert.True(sim.State.NextOperation == sim.State.Now.AddHours(Admiralty.OperationCooldownHours), "the next board after the cooldown");
        sim.State.NextOperation = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.Operations.Any(o => o.Status == OrderStatus.Offered), "one under way leaves room for a board");
        foreach (AdmiraltyOperation offer in sim.Admiralty.OpenOperations.Where(o => o.Status == OrderStatus.Offered).Take(1).ToList())
            sim.Admiralty.Accept(offer);
        Assert.True(sim.State.Operations.Count(o => o.Status == OrderStatus.Active) == Admiralty.MaxOperations, "two under way");
        int count = sim.State.Operations.Count;
        sim.State.NextOperation = sim.State.Now;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(sim.State.Operations.Count == count, "no board with two under way");
    }

    // ((Rework G2) One of a board declined, the others stay; a board left unanswered lapses as one: one reminder, one paper.)
    public static void ABoardLapsesAsOne()
    {
        var (sim, eastSea) = Threatened(fog: false);
        Reinforce(sim, eastSea);
        RedShipping(sim);
        List<AdmiraltyOperation> board = sim.Admiralty.OfferBoard("blue");
        Assert.True(board.Count >= 2, $"a board ({board.Count})");
        if (board.Count > 2)
        {
            sim.Admiralty.Decline(board[2]);
            Assert.True(board[0].Status == OrderStatus.Offered && board[1].Status == OrderStatus.Offered, "one declined, the others stay");
        }
        int messages = sim.State.Messages.Count(m => m.Text.Contains("awaits an answer"));
        sim.Advance(board[0].OfferLapses.AddHours(-1));
        Assert.True(sim.State.Messages.Count(m => m.Text.Contains("awaits an answer")) == messages + 1, "one reminder for the board");
        sim.Advance(board[0].OfferLapses.AddMinutes(1));
        Assert.True(board.All(o => o.Status != OrderStatus.Offered), "all gone");
        Assert.True(sim.State.Outcomes.Count == 1, $"one paper ({sim.State.Outcomes.Count})");
    }

    // ((Rework G2) No group of ours can be on the first phase's ground in time: not offered. Three warships are needed to hold an area, and
    // the map speed counts. An enemy stronger than all we can bring: offered with the staff's warning, on the briefing too.)
    public static void AnOfferNeedsAForceThatCanArrive()
    {
        var (sim, eastSea) = Threatened(fog: false);
        Reinforce(sim, eastSea);
        Assert.True(sim.Admiralty.OfferOperation("blue", OperationTemplate.FleetAction) is AdmiraltyOperation near, "in reach: offered");
        var (far, group) = Threatened(fog: false);
        Reinforce(far, group);
        foreach (TaskForce ours in far.State.TaskForces.Where(t => t.SideId == "blue"))
            ours.SpeedKnots = 0.1;
        Assert.True(far.Admiralty.OfferOperation("blue", OperationTemplate.FleetAction) == null, "out of reach in its 5 days: not offered");
        var (thin, fleet) = Threatened(fog: false);
        Reinforce(thin, fleet);
        foreach (TaskForce ours in thin.State.TaskForces.Where(t => t.SideId == "blue" && t.Name != "DESRON 15"))
            ours.SpeedKnots = 0.1;
        foreach (Hull ship in fleet.Ships.ToList())
            for (int i = 0; i < 6; i++)
                fleet.Ships.Add(new Hull { Id = thin.State.NextShipId(), UnitIni = ship.UnitIni, Name = $"Extra {fleet.Ships.Count}", Fuel = 1 });
        AdmiraltyOperation warned = thin.Admiralty.OfferOperation("blue", OperationTemplate.FleetAction);
        Assert.True(warned?.Warning?.Contains("thin") == true, $"thin: offered, with a warning ({warned?.Warning ?? "none"})");
    }

    // The amphibious operation's port: a base of ours the enemy took first (0.19: the counter-offensive), even when
    // one of his own is weaker.
    public static void TheCounterOffensiveRetakesOurBasesFirst()
    {
        // (ARG Tarawa: six battalions, 0.20: its landing ships' lift.)
        var (sim, _) = Threatened(edit: c => { c.ground.lift["usn_lha_tarawa"] = 3; c.ground.lift["usn_lpd_austin"] = 2; c.ground.lift["usn_lst_newport"] = 1; });
        sim.State.BaseOwner["white_beach"] = "red";
        sim.State.Garrisons["white_beach"] = 4;
        sim.State.Garrisons["fuzhou"] = 1;
        AdmiraltyOrder capture = sim.Invasions.CaptureOffer(sim.AI.View("blue"));
        Assert.True(capture?.BaseId == "white_beach", $"White Beach first ({capture?.BaseId})");
        sim.Admiralty.BeachChance = 0; // (the port, not the 25 % beach)
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue");
        Assert.True(operation?.Template == OperationTemplate.Amphibious && sim.Admiralty.PhasesOf(operation).Last().BaseId == "white_beach", $"the first operation: retake it ({operation?.Template})");
    }

    // An operation's phases run in turn once it is accepted; a phase failed fails the operation, the rest called off,
    // its penalty paid (what was earned kept).
    public static void OperationPhasesRunInTurn()
    {
        var (sim, _) = Threatened(edit: RedDepot);
        sim.State.Renown["blue"] = 200;
        // ((Rework N4) Its raid on his lanes into the port.)
        var (operation, phases) = SeaControlWithRaid(sim);
        Assert.True(operation != null && operation.Status == OrderStatus.Offered, "a sea control operation offered");
        Assert.True(phases.Count == 3 && phases.All(p => p.Status == OrderStatus.Pending), string.Join(", ", phases.Select(p => $"{p.Kind} {p.Status}")));
        Assert.True(sim.Admiralty.Accept(operation) == null && phases[0].Status == OrderStatus.Active && phases[1].Status == OrderStatus.Pending, "the first phase begins");
        phases[0].Progress = phases[0].Required;
        int renown = sim.State.RenownOf("blue");
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(phases[0].Status == OrderStatus.Completed && phases[1].Status == OrderStatus.Active && sim.State.RenownOf("blue") == renown + phases[0].RewardRenown,
            "phase 1 done, paid; phase 2 begins");
        // (No shipping gets in meanwhile: the raid runs to its deadline.)
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.Convoy != null);
        sim.Advance(phases[1].Deadline.AddMinutes(1));
        Assert.True(phases[1].Status == OrderStatus.Failed && phases[2].Status == OrderStatus.Cancelled && operation.Status == OrderStatus.Failed,
            $"phase 2 failed: the operation failed ({phases[1].Status}, {phases[2].Status}, {operation.Status})");
        Assert.True(sim.State.RenownOf("blue") == renown + phases[0].RewardRenown - operation.PenaltyRenown, $"its penalty, phase 1 kept ({sim.State.RenownOf("blue")})");
    }

    // Declined, an operation's phases are declined with it, and the next comes sooner; unanswered, it lapses.
    public static void OperationDeclinedOrLapsed()
    {
        var (sim, _) = Threatened();
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        Assert.True(sim.Admiralty.Decline(operation) == null && operation.Status == OrderStatus.Declined
                    && sim.Admiralty.PhasesOf(operation).All(p => p.Status == OrderStatus.Declined), "declined, its phases too");
        Assert.True(sim.State.NextOperation == sim.State.Now.AddHours(Admiralty.OperationCooldownHours / 2), "the next sooner");
        AdmiraltyOperation second = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        Assert.True(second != null && sim.Admiralty.PhasesOf(second).Last().BaseId != sim.Admiralty.PhasesOf(operation).Last().BaseId, "not the port just turned down");
        sim.State.NextOperation = System.DateTime.MaxValue;
        sim.Advance(sim.State.Now.AddHours(Admiralty.OfferHours).AddMinutes(1));
        Assert.True(second.Status == OrderStatus.Lapsed && sim.Admiralty.OpenOperations.Count == 0, $"lapsed ({second.Status})");
    }

    // A phase whose object is gone (the port to blockade no longer the enemy's) calls the operation off, at no cost.
    public static void PhaseGoneCallsTheOperationOff()
    {
        var (sim, _) = Threatened();
        sim.State.Renown["blue"] = 200;
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        sim.Admiralty.Accept(operation);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        sim.State.BaseOwner[phases.Last().BaseId] = "blue";
        phases[0].Progress = phases[0].Required;
        sim.Advance(sim.State.Now.AddMinutes(1));
        sim.Advance(sim.State.Now.AddMinutes(10));
        Assert.True(phases[1].Status == OrderStatus.Cancelled && operation.Status == OrderStatus.Cancelled, $"called off ({phases[1].Status}, {operation.Status})");
        Assert.True(sim.State.RenownOf("blue") == 200 + phases[0].RewardRenown, $"phase 1 paid, no penalty ({sim.State.RenownOf("blue")})");
    }

    // All phases done: the operation's bonus. A fleet action counts its capital ships sunk (wherever they are sunk).
    public static void OperationDonePaysItsBonus()
    {
        var (sim, eastSea) = Threatened(fog: false);
        Reinforce(sim, eastSea);
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.FleetAction);
        Assert.True(operation != null, "a fleet action offered");
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        Assert.True(phases.Select(p => p.Kind).SequenceEqual(new[] { OrderKind.FleetAction }) && phases[0].TargetHulls.Count > 0, "one phase: sink its capital ships");
        Assert.True(phases[0].Title.Contains(sim.Catalog.DisplayName(eastSea.Ships[0].UnitIni)), $"named, without the fog: {phases[0].Title}");
        sim.Admiralty.Accept(operation);
        int points = sim.State.PointsOf("blue");
        Assert.True(phases[0].Status == OrderStatus.Active, $"the action under way ({phases[0].Status})");
        eastSea.Ships.RemoveAll(s => phases[0].TargetHulls.Contains(s.Id));
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(operation.Status == OrderStatus.Completed && sim.State.PointsOf("blue") >= points + phases.Sum(p => p.RewardPoints) + operation.BonusPoints,
            $"done ({operation.Status}, {phases[0].Progress} sunk), bonus paid");
    }

    // Under the fog, an operation tells only what the Admiralty knows: the enemy force's make-up unnamed, and its area
    // round a rough fix (the force within it, not at its centre).
    public static void OperationsKeepTheFog()
    {
        var (sim, eastSea) = Threatened();
        Reinforce(sim, eastSea);
        sim.State.IntelOf("blue").Contacts.Clear();
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.FleetAction);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        Assert.True(eastSea.Ships.All(s => !phases[0].Title.Contains(sim.Catalog.DisplayName(s.UnitIni)) && !phases[0].Briefing.Contains(sim.Catalog.DisplayName(s.UnitIni))),
            $"no classes named: {phases[0].Title}. {phases[0].Briefing}");
        double off = GeoPoint.DistanceNm(phases[0].Area, eastSea.Position);
        Assert.True(off > 0.5 && off <= phases[0].AreaNm, $"a rough fix ({off:0} nm off, area {phases[0].AreaNm:0} nm)");
    }

    // A sea control operation's blockade counts the hours a task force spends off the port.
    public static void BlockadeCountsHoursOffThePort()
    {
        var (sim, _) = Threatened();
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        sim.Admiralty.Accept(operation);
        List<AdmiraltyOrder> phases = sim.Admiralty.PhasesOf(operation).ToList();
        for (int p = 0; p < phases.Count - 1; p++)
        {
            phases[p].Progress = phases[p].Required;
            sim.Advance(sim.State.Now.AddMinutes(1));
        }
        AdmiraltyOrder blockade = phases.Last();
        Assert.True(blockade.Kind == OrderKind.Blockade && blockade.Status == OrderStatus.Active && sim.State.OwnerOf(blockade.BaseId) == "red", $"the blockade under way ({blockade.Status})");
        TaskForce desron = Desron(sim);
        desron.Position = GeoPoint.Offset(blockade.Area, 90, 20);
        for (int i = 0; i < 10; i++)
            sim.Advance(sim.State.Now.AddHours(1));
        Assert.InRange(blockade.Progress, 9, 10.01, "hours off the port");
        for (int i = 0; i < 16; i++)
            sim.Advance(sim.State.Now.AddHours(1));
        Assert.True(blockade.Status == OrderStatus.Completed && operation.Status == OrderStatus.Completed, $"24 hours: done ({blockade.Status}, {operation.Status})");
    }

    // The briefings read as the game's: an order's with its report and source; an operation's with its phases in turn.
    public static void OrderBriefingsReadAsTheGamesOwn()
    {
        var (sim, eastSea) = Threatened();
        SendAt(sim, eastSea, Desron(sim));
        sim.Advance(sim.State.Now.AddMinutes(1));
        Briefing order = OrderBriefing.Of(sim, sim.Admiralty.Standing.Single());
        Assert.True(order.Subject.StartsWith("WARNING ORDER - INTERCEPT") && order.Sections.First().Lines.Any(l => l.StartsWith("Source: ")), $"{order.Subject}: {order.Text()}");
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        Briefing plan = OrderBriefing.Of(sim, operation);
        List<string> execution = plan.Sections.First(s => s.Title == "EXECUTION").Lines;
        Assert.True(plan.Subject == $"OPORDER - OPERATION {operation.Name} (SEA CONTROL)" && execution.Count == operation.Phases.Count && execution[0].StartsWith("Phase 1: "), plan.Text());
        System.Xml.Linq.XDocument.Parse(BriefingPaper.Paper(plan));
    }

    // (Audit L08) Orders and operations ended long ago are dropped once a game day, unless something reads them: the 10 newest ended of
    // each kind (the panel's history), a war-plan order, an unread paper's, one that ended only lately; an operation's phases go with it.
    // What they counted is kept (done, failed, renown earned; the operations offered, for the code names), and saved.
    public static void EndedOrdersArePrunedOnceNothingReadsThem()
    {
        CampaignSim sim = TestWorld.NewSim();
        CampaignState state = sim.State;
        System.DateTime old = state.Now.AddDays(-5);
        AdmiraltyOrder Ended(OrderStatus status, System.DateTime offered, int operationId = 0)
        {
            var order = new AdmiraltyOrder { Id = state.NextId(), SideId = "blue", Kind = OrderKind.Intercept, Title = "order", Status = status,
                                             Offered = offered, OfferLapses = offered.AddHours(12), RewardRenown = 3, OperationId = operationId };
            state.AdmiraltyOrders.Add(order);
            return order;
        }
        AdmiraltyOperation Operation(System.DateTime offered)
        {
            var operation = new AdmiraltyOperation { Id = state.NextId(), SideId = "blue", Name = "OP", Status = OrderStatus.Completed, Offered = offered,
                                                     OfferLapses = offered.AddHours(12), BonusRenown = 7 };
            AdmiraltyOrder phase = Ended(OrderStatus.Completed, offered, operation.Id);
            phase.RewardRenown = 2;
            operation.Phases.Add(phase.Id);
            state.Operations.Add(operation);
            return operation;
        }
        var dropped = new List<AdmiraltyOrder>
        {
            Ended(OrderStatus.Completed, old.AddHours(-6)), Ended(OrderStatus.Completed, old.AddHours(-5)), Ended(OrderStatus.Failed, old.AddHours(-4)),
            Ended(OrderStatus.Declined, old.AddHours(-3)),
        };
        AdmiraltyOrder plan = Ended(OrderStatus.Completed, old.AddHours(-12));
        plan.WarPlan = 1;
        AdmiraltyOrder papered = Ended(OrderStatus.Failed, old.AddHours(-11));
        state.Outcomes.Add(new OrderOutcome { Id = state.NextId(), SideId = "blue", OrderId = papered.Id, Status = OrderStatus.Failed });
        AdmiraltyOrder lately = Ended(OrderStatus.Completed, old.AddHours(-10));
        lately.Deadline = state.Now.AddHours(-10);
        var newest = Enumerable.Range(0, Admiralty.KeptEnded).Select(i => Ended(OrderStatus.Lapsed, old.AddHours(i))).ToList();
        AdmiraltyOperation gone = Operation(old.AddDays(-1));
        AdmiraltyOrder gonephase = state.AdmiraltyOrders.Single(o => o.Id == gone.Phases[0]);
        List<AdmiraltyOperation> operations = Enumerable.Range(0, Admiralty.KeptEnded).Select(i => Operation(old.AddHours(i))).ToList();
        // An operation ended long ago, older than the history's, but one of its phases still open: kept, and its phase with it.
        AdmiraltyOperation open = Operation(old.AddDays(-2));
        AdmiraltyOrder openPhase = state.AdmiraltyOrders.Single(o => o.Id == open.Phases[0]);
        openPhase.Status = OrderStatus.Active;
        openPhase.Deadline = state.Now.AddDays(1);
        int before = state.AdmiraltyOrders.Count;

        sim.Advance(state.Now.AddMinutes(1));
        Assert.True(dropped.All(o => !state.AdmiraltyOrders.Contains(o)) && !state.AdmiraltyOrders.Contains(gonephase) && !state.Operations.Contains(gone),
            "the old ones, and the old operation with its phase, dropped");
        Assert.True(newest.All(state.AdmiraltyOrders.Contains) && operations.All(state.Operations.Contains) && state.AdmiraltyOrders.Contains(plan)
                    && state.AdmiraltyOrders.Contains(papered) && state.AdmiraltyOrders.Contains(lately) && state.AdmiraltyOrders.Count >= before - 5,
            "kept: the history's newest, the war plan's, an unread paper's, one ended lately");
        Assert.True(state.Operations.Contains(open) && state.AdmiraltyOrders.Contains(openPhase), "kept: an old operation with a phase still open, and that phase");
        AdmiraltyPruned pruned = state.AdmiraltyPruned;
        Assert.True(pruned.Done == 3 && pruned.Failed == 1 && pruned.Renown == 3 + 3 + 2 + 7 && pruned.OperationsOf("blue") == 1,
            $"what they counted kept (done {pruned.Done}, failed {pruned.Failed}, renown {pruned.Renown}, operations {pruned.OperationsOf("blue")})");
        Assert.True(pruned.Next == state.Now.AddMinutes(-1).AddHours(Admiralty.PruneEveryHours) || pruned.Next > state.Now, "the next once a day");

        var header = new CampaignSave.Header { CampaignId = state.Definition.Id, CampaignName = state.Definition.name, Name = "Test", SavedAt = new System.DateTime(2026, 9, 29), CampaignTime = state.Now };
        string saved = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(saved, state.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.AdmiraltyPruned.Done == 3 && loaded.AdmiraltyPruned.Renown == pruned.Renown && loaded.AdmiraltyPruned.OperationsOf("blue") == 1
                    && loaded.AdmiraltyPruned.Next == pruned.Next, $"saved ({refused})");
    }

    // The Admiralty's state is saved: its orders, operations and what it has weighed; loaded, it saves the same.
    public static void AdmiraltyIsSaved()
    {
        var (sim, eastSea) = Threatened();
        SendAt(sim, eastSea, Desron(sim));
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        sim.Admiralty.Accept(operation);
        var header = new CampaignSave.Header
        {
            CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test",
            SavedAt = new System.DateTime(2026, 9, 29, 12, 0, 0), CampaignTime = sim.State.Now, PlayerSideId = sim.State.PlayerSideId,
        };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        Assert.True(loaded.Operations.Count == 1 && loaded.Operations[0].Phases.SequenceEqual(operation.Phases) && loaded.Operations[0].Status == OrderStatus.Active,
            "the operation and its phases");
        Assert.True(loaded.AdmiraltyOrders.Count == sim.State.AdmiraltyOrders.Count && loaded.IntelWeighed.Count == sim.State.IntelWeighed.Count && loaded.IntelWeighed.Count > 0
                    && loaded.NextIntelWatch == sim.State.NextIntelWatch, "its orders, what it weighed, its next look");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
    }

    // A real enemy invasion (the AI's InvasionTask, 0.20: holding off the port Invasions.InvadeHours) decides the defence:
    // while it holds, nothing is paid; the base taken fails the order (`taken`), its landing ships sunk first fulfil it.
    private static void Pass(CampaignSim sim) => TestWorld.Pass(sim);

    private static (CampaignSim Sim, AdmiraltyOrder Order) LandingFought(bool taken)
    {
        var (sim, eastSea) = Threatened();
        BaseDefinition sasebo = sim.State.Definition.Base("sasebo");
        eastSea.Position = GeoPoint.Offset(sim.State.Position(sasebo), 250, 100);
        var (task, troops) = LandAtSasebo(sim, eastSea);
        sim.Advance(sim.State.Now.AddMinutes(1));
        var (operation, order) = Counter(sim);
        sim.Admiralty.Accept(operation);
        int points = sim.State.PointsOf("blue");
        eastSea.Position = GeoPoint.Offset(sim.State.Position(sasebo), 250, 10);
        eastSea.Route.Clear();
        for (int step = 0; step < 6; step++)
        {
            Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        Assert.True(task.HoldSince != null && !task.Landed, $"holding off Sasebo (since {task.HoldSince})");
        Assert.True(order.Status == OrderStatus.Active && sim.State.PointsOf("blue") == points, $"undecided while it holds ({order.Status})");
        if (!taken)
            eastSea.Ships.RemoveAll(troops.Contains);
        for (int step = 0; step < 6 * (int)Invasions.InvadeHours; step++)
        {
            Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(10));
        }
        return (sim, order);
    }

    public static void LandingTakingTheBaseFailsTheDefence()
    {
        var (sim, order) = LandingFought(taken: true);
        Assert.True(sim.State.OwnerOf("sasebo") == "red" && order.Status == OrderStatus.Failed, $"Sasebo taken ({sim.State.OwnerOf("sasebo")}): failed ({order.Status})");
    }

    public static void LandingThrownBackFulfilsTheDefence()
    {
        var (sim, order) = LandingFought(taken: false);
        Assert.True(sim.State.OwnerOf("sasebo") == "blue" && order.Status == OrderStatus.Completed, $"Sasebo held ({sim.State.OwnerOf("sasebo")}): done ({order.Status})");
    }

    // A raid on a convoy of fewer merchants than reported: its last merchant sunk by us, the raid is done.
    public static void RaidOnALoneMerchantCanBeDone()
    {
        var (sim, _) = Threatened();
        TaskForce convoy = sim.Supply.Sail("red", sim.State.Definition.Base("vladivostok"), sim.State.Definition.Base("korsakov"), new BaseStock { ShipFuelT = 2000 });
        List<Hull> merchants = convoy.Convoy.Merchants(convoy).ToList();
        convoy.Ships.RemoveAll(s => merchants.Skip(1).Contains(s));
        sim.Advance(sim.State.Now.AddMinutes(1));
        AdmiraltyOrder order = sim.Admiralty.Standing.Single(o => o.Kind == OrderKind.Interdict);
        sim.Admiralty.Accept(order);
        order.Required = 2;
        // (Sunk in a battle: Battles.Fought counts it.)
        convoy.Ships.Remove(merchants[0]);
        order.Progress = 1;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(order.Status == OrderStatus.Completed, $"its only merchant sunk: done ({order.Status})");
    }

    // A sea control operation's raid on shipping is dropped as it would begin when none is bound for the port any more.
    public static void MootRaidPhaseIsDropped()
    {
        var (sim, _) = Threatened(edit: RedDepot);
        // ((Rework N4) On the lanes: moot once he has no lane into the port; here the phase pointed at a port of his no lane runs into, one
        // of his depots, as if its lanes had gone.)
        var (operation, phases) = SeaControlWithRaid(sim);
        sim.Admiralty.Accept(operation);
        phases[1].BaseId = sim.State.Definition.bases.First(b => sim.State.IsDepot(b) && sim.State.OwnerOf(b.id) == "red" && !sim.Lanes.Network.Lanes.Any(l => l.ToId == b.id)).id;
        phases[0].Progress = phases[0].Required;
        sim.Advance(sim.State.Now.AddMinutes(1));
        Assert.True(phases[1].Kind == OrderKind.Interdict && phases[1].Status == OrderStatus.Cancelled && phases[2].Status == OrderStatus.Active && operation.Status == OrderStatus.Active,
            $"raid dropped, blockade begins ({phases[1].Status}, {phases[2].Status}, {operation.Status})");
    }

    // (COMMAND-12) As Theatre Commander a lone order is offered only when a group of ours can be there in time: the enemy
    // flotilla 200 nm off Sasebo is in reach in three days, not in one hour; another side's orders are not tested.
    public static void TheatreCommandersLoneOrdersNeedSomethingInReach()
    {
        var (sim, eastSea) = Threatened();
        AdmiraltyOrder Intercept(double hours, string side = "blue") => new AdmiraltyOrder
        {
            SideId = side, Kind = OrderKind.Intercept, Area = eastSea.Position, AreaNm = 20, DurationHours = hours, Required = 1, TargetId = eastSea.Id,
        };
        Assert.True(sim.Admiralty.Fits(Intercept(72)), "three days: in reach");
        Assert.True(!sim.Admiralty.Fits(Intercept(1)), "one hour: nothing of ours gets there");
        Assert.True(sim.Admiralty.Fits(Intercept(1, "red")), "another side's: not tested");
    }

    // (1.0.1 aswOrder, players: "a Career ASW order with no ASW ships") A submarine to hunt is offered only when a ship that can hunt one is in
    // reach: an anti-submarine ship, an attack submarine or an anti-submarine helicopter aboard; replenishment ships alone (and no patrol
    // aircraft) can't.
    public static void ASubmarineHuntNeedsAnAntiSubmarineShip()
    {
        var (sim, eastSea) = Threatened();
        AdmiraltyOrder hunt = new AdmiraltyOrder
        {
            SideId = "blue", Kind = OrderKind.HuntSubmarine, Area = eastSea.Position, AreaNm = 20, DurationHours = 72, Required = 1, TargetId = eastSea.Id,
        };
        sim.State.Squadrons.RemoveAll(q => q.SideId == "blue");
        Assert.True(sim.Admiralty.Fits(hunt), "the blue fleets' frigates and destroyers in reach");
        List<Hull> ships = sim.State.TaskForces.Where(t => t.SideId == "blue").SelectMany(t => t.Ships).ToList();
        foreach (Hull ship in ships)
        {
            ship.UnitIni = "usn_ao_t2";
            ship.Variant = null;
        }
        Assert.True(!sim.Admiralty.Fits(hunt), "oilers only: no hunt");
        ships[0].UnitIni = "usn_ffg_oliver_hazard_perry";
        Assert.True(sim.Admiralty.Fits(hunt), "one frigate: a hunt");
    }

    // (1.0.1 package 5: a surprise-sub ambush that sank 2 boats in the circle used to count nothing.) A Hunt the submarine order on
    // the East Sea flotilla (the intelligence's boat) counts another enemy submarine sunk in a battle fought within its circle; one sunk in a
    // battle outside it counts nothing.
    public static void ASubmarineSunkInTheHuntsCircleCounts()
    {
        foreach (bool inside in new[] { true, false })
        {
            var (sim, eastSea) = Threatened(fog: false);
            var point = new GeoPoint(27.5, 125.0);
            var hunt = new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.HuntSubmarine, Title = "Hunt the submarine", Area = inside ? point : GeoPoint.Offset(point, 0, 300),
                AreaNm = 60, DurationHours = 72, Required = 1, TargetId = eastSea.Id, Status = OrderStatus.Active, Offered = sim.State.Now, Issued = sim.State.Now,
                Deadline = sim.State.Now.AddHours(72),
            };
            sim.State.AdmiraltyOrders.Add(hunt);
            // (A boat of red's no report named: a new group, as the surprise submarines are.)
            var boat = new TaskForce { Id = sim.State.NextId(), SideId = "red", Nation = eastSea.Nation, Name = "Hidden boat", Position = GeoPoint.Offset(point, 90, 10), SpeedKnots = 5 };
            boat.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "rus_ss_kilo", Name = "B-1", Fuel = 1 });
            sim.State.TaskForces.Add(boat);
            eastSea.Position = GeoPoint.Offset(point, 300, 250);
            TaskForce desron = Desron(sim);
            desron.Position = GeoPoint.Offset(point, 270, 5);
            var engagement = new Engagement { Id = 996, Point = point, PlayerSideId = "blue", EnemySideId = "red" };
            var deployment = new Deployment();
            deployment.TaskForces.Add(desron);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            var sunk = new HashSet<string>(plan.Units.Where(u => u.TaskForce == boat).Select(u => u.Tag));
            Assert.True(sunk.Count == 1 && plan.Units.All(u => u.TaskForce != eastSea), $"the boat in the battle, the flotilla not ({sunk.Count})");
            sim.Battles.Apply(plan, sunk, 1);
            System.Console.WriteLine($"    {(inside ? "inside" : "outside")} the circle: progress {hunt.Progress}, {hunt.Status}");
            Assert.True(inside ? hunt.Progress == 1 : hunt.Progress == 0, $"{(inside ? "inside" : "outside")} the circle: progress {hunt.Progress}");
        }
    }

    // ((1.0.3, B8: the lane raid counted nothing while a submarine hunted; it worked when the group was on normal) A raid
    // on the lanes counts an enemy merchant sunk in a battle within its circle, at a merchant's tonnage, whatever her group; outside it nothing.
    public static void AMerchantSunkInALaneRaidsCircleCounts()
    {
        foreach (bool inside in new[] { true, false })
        {
            var (sim, eastSea) = Threatened(fog: false, edit: RedDepot);
            var point = new GeoPoint(27.5, 125.0);
            string port = sim.Lanes.Network.Lanes.First(l => l.SideId == "red").ToId;
            var raid = new AdmiraltyOrder
            {
                Id = sim.State.NextId(), SideId = "blue", Kind = OrderKind.Interdict, OnLanes = true, Title = "Raid the lanes", BaseId = port,
                Area = inside ? point : GeoPoint.Offset(point, 0, 300), AreaNm = 50, DurationHours = 72, Required = 100000, Status = OrderStatus.Active,
                Offered = sim.State.Now, Issued = sim.State.Now, Deadline = sim.State.Now.AddHours(72),
            };
            sim.State.AdmiraltyOrders.Add(raid);
            // (A merchant of red's met by our hunting group: no lane traffic of the port's.)
            var merchant = new TaskForce { Id = sim.State.NextId(), SideId = "red", Nation = eastSea.Nation, Name = "Red freighter", Position = GeoPoint.Offset(point, 90, 10), SpeedKnots = 10 };
            merchant.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = "civ_ms_cargo", Name = "Kapitan", Fuel = 1 });
            sim.State.TaskForces.Add(merchant);
            eastSea.Position = GeoPoint.Offset(point, 300, 250);
            TaskForce desron = Desron(sim);
            desron.Position = GeoPoint.Offset(point, 270, 5);
            var engagement = new Engagement { Id = 997, Point = point, PlayerSideId = "blue", EnemySideId = "red" };
            var deployment = new Deployment();
            deployment.TaskForces.Add(desron);
            BattlePlan plan = sim.Battles.Plan(engagement, deployment);
            var sunk = new HashSet<string>(plan.Units.Where(u => u.TaskForce == merchant).Select(u => u.Tag));
            Assert.True(sunk.Count == 1, $"the merchant in the battle ({sunk.Count})");
            // ((1.0.3: scaled to a quarter) A merchant's tonnage at Admiralty.RaidBattleShare.)
            double tonnes = sim.Flow.MerchantTonnageOf("red") * Admiralty.RaidBattleShare;
            sim.Battles.Apply(plan, sunk, 1);
            Assert.True(tonnes > 0 && (inside ? System.Math.Abs(raid.Progress - tonnes) < 1e-6 : raid.Progress == 0),
                        $"{(inside ? "inside" : "outside")} the circle: progress {raid.Progress} ({tonnes:0} t a merchant)");
        }
    }
}
