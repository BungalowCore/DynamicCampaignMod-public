using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework G5) The player's own operations and his changes (Sim/AdmiraltyPlans): planned where the
// board is; the board's types on a target from their own lists and four one-phase types; times bounded half to double; hold areas placed;
// issued in Theatre Commander, proposed in Career and answered at once in the superior's voice; apart from the board's slots, one at a time;
// more time once, calling off at the cost of failing, a staff offer changed before it is accepted.
internal static class AdmiraltyPlanTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    // The Admiralty tests' threatened world (Theatre Commander), DESRON 15 at sea; or a Career game at `level`'s post holding it.
    private static (CampaignSim Sim, TaskForce Desron) World(CommandLevel? career = null)
    {
        var (sim, _) = AdmiraltyTests.Threatened(edit: c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            c.ranks = Pacific.ranks;
        });
        TaskForce desron = sim.State.TaskForces.First(t => t.Name == "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Route.Clear();
        if (career is CommandLevel level)
        {
            sim.State.Sectors = SectorMap.For(Pacific);
            sim.State.Mode = CampaignMode.Career;
            sim.State.Command.Sync(sim.State);
            CommandTree tree = sim.State.Command;
            CommandNode node = tree.NodeOf(desron.Id);
            CommandNode post = level == CommandLevel.Fleet ? tree.FleetOf(node) : level == CommandLevel.Sector ? tree.SectorOf(node) : node;
            sim.State.CareerProgress.Rank = level == CommandLevel.Fleet ? 3 : level == CommandLevel.Sector ? 2 : 0;
            Assert.True(Career.SetPlayerNode(sim.State, post, tell: false) == null, "(his post)");
            Promotions.Tick(sim.State, sim.Catalog);
        }
        return (sim, desron);
    }

    private static PlanDraft DraftOn(CampaignSim sim, OperationTemplate template)
    {
        List<PlanTarget> targets = sim.Admiralty.PlanTargets(template);
        Assert.True(targets.Count > 0, $"(targets for {template})");
        PlanDraft draft = targets.Select(t => sim.Admiralty.Draft(template, t)).FirstOrDefault(d => d != null);
        Assert.True(draft != null, $"(a {template} draft)");
        return draft;
    }

    // Theatre Commander: a sea control planned on an enemy port from its list, issued at once (no answer to wait for), under way, planned; a
    // second plan refused while it runs; the staff's board still comes (apart from the slots), and its end leaves the board's cooldown alone.
    public static void TheatreCommanderPlansAndIssues()
    {
        var (sim, _) = World();
        Assert.True(sim.Admiralty.PlanRefused("blue") == null, "Theatre Commander plans");
        PlanDraft draft = DraftOn(sim, OperationTemplate.SeaControl);
        Assert.True(draft.Phases.Count >= 2 && draft.Phases[0].Kind == OrderKind.Barrier && draft.Standard.Count == draft.Phases.Count && draft.Needed == Admiralty.HoldWarships,
                    $"the type's own phases: {string.Join(", ", draft.Phases.Select(p => p.Kind))}");
        PlanResult issued = sim.Admiralty.Issue(draft);
        AdmiraltyOperation op = issued.Operation;
        Assert.True(issued.Done && op != null && op.Planned && op.Status == OrderStatus.Active && sim.Admiralty.PhasesOf(op).First().Status == OrderStatus.Active
                    && issued.Text.Contains("planned by you"), issued.Text);
        Assert.True(sim.Admiralty.PlanRefused("blue")?.Contains("One planned operation at a time") == true, "one at a time");
        sim.State.NextOperation = sim.State.Now;
        sim.Admiralty.Update(0.1);
        Assert.True(sim.State.Operations.Any(o => o.SideId == "blue" && o.Status == OrderStatus.Offered), "the board comes all the same: apart from the slots");
    }

    // (Audit L08) The code word promised on the draft card is the one issued, once old operations have been pruned.
    public static void TheCodeWordPromisedIsTheOneGivenAfterAPrune()
    {
        var (sim, _) = World();
        sim.State.AdmiraltyPruned.Operations["blue"] = 3;
        string promised = sim.Admiralty.NextName("blue");
        PlanResult issued = sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.SeaControl));
        Assert.True(issued.Done && issued.Operation.Name == promised, $"promised {promised}, given {issued.Operation?.Name}");
    }

    // Times bounded half to double the type's, at the same pay; a hold never under its own hours; the briefing's "within" said again.
    public static void PhaseTimesAreBounded()
    {
        var (sim, _) = World();
        PlanDraft draft = DraftOn(sim, OperationTemplate.Blockade);
        AdmiraltyOrder blockade = draft.Phases[0];
        double standard = draft.Standard[0];
        int pay = blockade.RewardPoints;
        Assert.True(sim.Admiralty.SetHours(draft, 0, 10000) == standard * Admiralty.PlanTimeMost && blockade.DurationHours == standard * 2, "at most double");
        Assert.True(blockade.Briefing.Contains($"within {TimeText.Span(standard * 2)}"), blockade.Briefing);
        double least = sim.Admiralty.SetHours(draft, 0, 1);
        Assert.True(least == Math.Max(standard * Admiralty.PlanTimeLeast, blockade.Required + 1) && blockade.RewardPoints == pay, $"at least half, the hold's hours: {least}");
    }

    // A barrier's point placed on the map (moved to the sea), the estimate made again.
    public static void ABarrierIsPlacedOnTheMap()
    {
        var (sim, desron) = World();
        PlanDraft draft = DraftOn(sim, OperationTemplate.Barrier);
        Assert.True(draft.Placeable(0) && draft.Phases[0].Kind == OrderKind.Barrier && draft.Template == OperationTemplate.Barrier, "(a barrier, placeable)");
        GeoPoint at = GeoPoint.Offset(desron.Position, 180, 40);
        Assert.True(sim.Admiralty.SetArea(draft, 0, at) && GeoPoint.DistanceNm(draft.Phases[0].Area, at) < 20, "placed");
        PlanDraft blockade = DraftOn(sim, OperationTemplate.Blockade);
        Assert.True(!blockade.Placeable(0) && !sim.Admiralty.SetArea(blockade, 0, at), "a blockade sits off its port");
    }

    // In Career a fleet's post proposes to headquarters, answered at once: approved when his ships can be there, in a staff's voice (no one
    // person above a fleet); refused when nothing of his can, nothing started. A task force's post doesn't plan.
    public static void CareerProposesAndIsAnsweredAtOnce()
    {
        var (sim, desron) = World(CommandLevel.Fleet);
        Assert.True(sim.Admiralty.PlanRefused("blue") == null, "a fleet plans");
        PlanDraft near = DraftOn(sim, OperationTemplate.Barrier);
        sim.Admiralty.SetArea(near, 0, GeoPoint.Offset(desron.Position, 90, 20));
        PlanResult yes = sim.Admiralty.Issue(near);
        Assert.True(yes.Done && yes.Operation?.Planned == true && yes.Text.ToLowerInvariant().Contains("approved") && !yes.Text.ToLowerInvariant().Contains("not approved")
                    && sim.State.Messages.Any(m => m.Text.StartsWith(Career.SuperiorName(sim.State))), yes.Text);
        Assert.True(sim.State.NextPlanned > sim.State.Now, "an approved proposal uses up the day");

        var (far, desron2) = World(CommandLevel.Fleet);
        PlanDraft distant = DraftOn(far, OperationTemplate.Barrier);
        far.State.TaskForces.RemoveAll(t => t.SideId == "blue" && Career.Commands(far.State, t) && t != desron2);
        while (desron2.Ships.Count > 1)
            desron2.Ships.RemoveAt(desron2.Ships.Count - 1);
        PlanResult no = far.Admiralty.Issue(distant);
        Assert.True(!no.Done && no.Text.ToLowerInvariant().Contains("not approved") && !far.State.Operations.Any(o => o.Planned), no.Text);
        Assert.True(far.Admiralty.PlanRefused("blue") == null, "a proposal refused doesn't use up the day");

        var (captain, _) = World(CommandLevel.TaskForce);
        Assert.True(captain.Admiralty.PlanRefused("blue")?.Contains("fleet's or the theatre's") == true, "a task force doesn't plan");
    }

    // At most one planned operation in any 24 hours, whatever became of the last one.
    public static void OnePlannedOperationADay()
    {
        var (sim, _) = World();
        PlanResult first = sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.Blockade));
        Assert.True(first.Done, first.Text);
        Assert.True(sim.Admiralty.PlanRefused("blue")?.Contains("One planned operation at a time") == true, "while it runs, the one-at-a-time reason");
        Assert.True(sim.Admiralty.CallOff(first.Operation).Done, "(called off)");
        Assert.True(sim.Admiralty.PlanRefused("blue")?.Contains("One planned operation a day") == true, $"ended at once, the day still holds: {sim.Admiralty.PlanRefused("blue")}");
        Assert.True(Math.Abs((sim.State.NextPlanned - sim.State.Now).TotalHours - Admiralty.PlanEveryHours) < 0.001, "24 hours from the issue");
        PlanResult second = sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.Blockade));
        Assert.True(!second.Done && second.Text.Contains("One planned operation a day") && sim.State.Operations.Count(o => o.Planned) == 1, second.Text);
        sim.State.NextPlanned = sim.State.Now.AddMinutes(1);
        Assert.True(sim.Admiralty.PlanRefused("blue") != null, "a minute short");
        sim.State.NextPlanned = sim.State.Now;
        Assert.True(sim.Admiralty.PlanRefused("blue") == null, "the day over");
        // (Another type: the blockade's own wait (48 h) still runs.)
        Assert.True(sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.Barrier)).Done, "the next one");
    }

    // (Each type of the player's own operations has its own cooldown, the daily limit kept.) An issue starts its
    // type's own wait (a barrier 72 h, a blockade 48 h, sea control 24 h, the cable tap and front support none); the type is refused until it
    // ends, others only by the day's limit; a proposal refused uses nothing; the waits are saved, an older save has none.
    public static void EachPlannedTypeWaitsItsOwnTime()
    {
        Assert.True(Admiralty.PlanTypeWaitHours(OperationTemplate.Barrier) == 72 && Admiralty.PlanTypeWaitHours(OperationTemplate.AswArea) == 72
                    && Admiralty.PlanTypeWaitHours(OperationTemplate.LandStrike) == 48 && Admiralty.PlanTypeWaitHours(OperationTemplate.LaneRaid) == 48
                    && Admiralty.PlanTypeWaitHours(OperationTemplate.Blockade) == 48 && Admiralty.PlanTypeWaitHours(OperationTemplate.SeaControl) == 24
                    && Admiralty.PlanTypeWaitHours(OperationTemplate.Amphibious) == 24 && Admiralty.PlanTypeWaitHours(OperationTemplate.ConvoyRun) == 24
                    && Admiralty.PlanTypeWaitHours(OperationTemplate.FleetAction) == 24 && Admiralty.PlanTypeWaitHours(OperationTemplate.CableTap) == 0, "the waits by type");
        var (sim, _) = World();
        DateTime start = sim.State.Now;
        PlanResult barrier = sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.Barrier));
        Assert.True(barrier.Done && sim.Admiralty.PlanTypeNext(OperationTemplate.Barrier) == start.AddHours(72) && sim.Admiralty.PlanTypeRefused(OperationTemplate.Barrier) != null
                    && sim.Admiralty.PlanTypeRefused(OperationTemplate.Blockade) == null, "a barrier issued: 72 h for barriers, nothing for the rest");
        Assert.True(sim.Admiralty.CallOff(barrier.Operation).Done, "(called off)");
        sim.State.Now = start.AddHours(25);
        PlanResult again = sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.Barrier));
        Assert.True(!again.Done && again.Text.StartsWith("One barrier every 72 h: the next not before") && sim.State.Operations.Count(o => o.Planned) == 1, again.Text);
        Assert.True(sim.State.NextPlanned <= sim.State.Now, "a refusal uses nothing of the day");
        PlanResult blockade = sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.Blockade));
        Assert.True(blockade.Done && sim.Admiralty.PlanTypeNext(OperationTemplate.Blockade) == sim.State.Now.AddHours(48), "another type: the day's limit only");
        Assert.True(sim.Admiralty.PlanTypesWaiting() != 0, "(the planner's bits)");

        // Saved and loaded with the game; an older save (no field) has no waits.
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Test", SavedAt = new DateTime(2026, 11, 10), CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && loaded.PlanTypeNext.Count == 2 && loaded.PlanTypeNext["Barrier"] == start.AddHours(72), $"saved ({refused})");
        CampaignState older = CampaignSave.Read(saved.Replace("\"PlanTypeNext\"", "\"PlanTypeNextGone\""), sim.State.Definition, out _, out string olderRefused);
        Assert.True(older != null && older.PlanTypeNext != null && older.PlanTypeNext.Count == 0, $"an older save: no waits ({olderRefused})");

        // In Career a proposal refused starts no wait.
        var (far, desron2) = World(CommandLevel.Fleet);
        PlanDraft distant = DraftOn(far, OperationTemplate.Barrier);
        far.State.TaskForces.RemoveAll(t => t.SideId == "blue" && Career.Commands(far.State, t) && t != desron2);
        while (desron2.Ships.Count > 1)
            desron2.Ships.RemoveAt(desron2.Ships.Count - 1);
        Assert.True(!far.Admiralty.Issue(distant).Done && far.Admiralty.PlanTypeRefused(OperationTemplate.Barrier) == null && far.State.PlanTypeNext.Count == 0, "refused: no wait");
    }

    // More time once (half the phase's time, never for a convoy's cover); calling off fails it: Theatre Commander's renown penalty, war will.
    public static void MoreTimeOnceAndCallingOffFails()
    {
        var (sim, _) = World();
        PlanResult issued = sim.Admiralty.Issue(DraftOn(sim, OperationTemplate.Blockade));
        AdmiraltyOperation op = issued.Operation;
        AdmiraltyOrder phase = sim.Admiralty.PhasesOf(op).First();
        DateTime due = phase.Deadline;
        PlanResult more = sim.Admiralty.MoreTime(op);
        Assert.True(more.Done && phase.MoreTimeGiven && Math.Abs((phase.Deadline - due).TotalHours - Math.Round(phase.DurationHours * Admiralty.MoreTimeShare)) < 0.01, more.Text);
        Assert.True(!sim.Admiralty.MoreTime(op).Done && sim.Admiralty.MoreTimeRefused(op).Contains("already"), "once");
        sim.State.Renown["blue"] = 200;
        double will = WarWill.Of(sim.State, "blue");
        PlanResult off = sim.Admiralty.CallOff(op);
        Assert.True(off.Done && op.Status == OrderStatus.Failed && sim.State.RenownOf("blue") == 200 - op.PenaltyRenown, $"called off: {op.Status}, renown {sim.State.RenownOf("blue")}");
        Assert.True(!WarWill.On(sim.State) || WarWill.Of(sim.State, "blue") < will, "war will down, as for a failure");
    }

    // A staff offer changed before it is accepted: its type on another target, in its place on the board until the same hour; the old one gone
    // quietly (no cost, no paper).
    public static void AStaffOfferIsChangedBeforeAccepting()
    {
        var (sim, _) = World();
        AdmiraltyOperation offer = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        Assert.True(offer != null && sim.Admiralty.ChangeRefused(offer) == null, "(a sea control on offer)");
        PlanDraft own = sim.Admiralty.ChangeDraft(offer);
        Assert.True(own != null && own.Template == OperationTemplate.SeaControl, "its draft");
        string oldPort = sim.Admiralty.PhasesOf(offer).Last().BaseId;
        PlanTarget other = sim.Admiralty.PlanTargets(OperationTemplate.SeaControl).FirstOrDefault(t => t.BaseId != oldPort);
        Assert.True(other != null, "(another port)");
        PlanDraft draft = sim.Admiralty.Draft(OperationTemplate.SeaControl, other);
        int outcomes = sim.State.Outcomes.Count;
        PlanResult changed = sim.Admiralty.ChangeOffer(offer, draft);
        Assert.True(changed.Done && offer.Status == OrderStatus.Cancelled && changed.Operation.Status == OrderStatus.Offered && changed.Operation.OfferLapses == offer.OfferLapses
                    && !changed.Operation.Planned && sim.Admiralty.PhasesOf(changed.Operation).Last().BaseId == other.BaseId && sim.State.Outcomes.Count == outcomes, changed.Text);
    }

    // A change starts from the offer's own target (its port), never another; an offer that can't be redrawn on its own target (a
    // beach whose cell is gone) gives no draft, and a front's escort (one cover phase) can't be changed.
    public static void AChangeKeepsItsOwnTargetOrIsRefused()
    {
        var (sim, _) = World();
        AdmiraltyOperation offer = sim.Admiralty.OfferOperation("blue", OperationTemplate.SeaControl);
        string port = sim.Admiralty.PhasesOf(offer).Last().BaseId;
        PlanDraft own = sim.Admiralty.ChangeDraft(offer);
        Assert.True(own != null && own.Target.BaseId == port && own.Phases.Last().BaseId == port, $"its own port: {own?.Target.BaseId} vs {port}");

        AdmiraltyOperation beach = Fake(sim, OperationTemplate.Amphibious, new AdmiraltyOrder { Kind = OrderKind.PrepareBeach, CellId = "no_such_cell", DurationHours = 96, Required = 12 });
        Assert.True(sim.Admiralty.ChangeRefused(beach) == null && sim.Admiralty.ChangeDraft(beach) == null, "a beach gone: no draft (NotRedrawn)");

        AdmiraltyOperation escort = Fake(sim, OperationTemplate.ConvoyRun, new AdmiraltyOrder { Kind = OrderKind.CoverConvoy, BaseId = port, DurationHours = 48, Required = 4 });
        Assert.True(sim.Admiralty.ChangeRefused(escort)?.Contains("front's escort") == true, "a front's escort: refused");
    }

    // An operation on offer with these phases, as Register would leave it.
    private static AdmiraltyOperation Fake(CampaignSim sim, OperationTemplate template, params AdmiraltyOrder[] phases)
    {
        var op = new AdmiraltyOperation { Id = sim.State.NextId(), SideId = "blue", Name = "TEST", Template = template, Status = OrderStatus.Offered, Offered = sim.State.Now, OfferLapses = sim.State.Now.AddHours(12) };
        foreach (AdmiraltyOrder p in phases)
        {
            p.Id = sim.State.NextId();
            p.SideId = "blue";
            p.OperationId = op.Id;
            p.Status = OrderStatus.Pending;
            p.Title = "TEST phase";
            sim.State.AdmiraltyOrders.Add(p);
            op.Phases.Add(p.Id);
        }
        sim.State.Operations.Add(op);
        return op;
    }
}
