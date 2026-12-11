using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // The Admiralty outcome paper (0.25: a panel pops up when an Admiralty order is complete, as the player otherwise has no
    // feedback for completion): every one of the player's orders on their own (a war-plan order among them) and operations that ends
    // done, failed, lapsed (an offer left unanswered) or withdrawn gets a paper (CampaignState.Outcomes, an OrderOutcome each, taken
    // as it ends: Paper), told in the briefing's style (OutcomePaper), which pauses the game until it is read (UI). Not for an order
    // or operation the player declined (his own answer), nor for an operation's phase that leads on to the next (its notice, with
    // the next phase's time, says it): the operation's paper comes when the whole operation ends, with each phase as it ended, and
    // the notice of the phase that ended it made routine (Quiet). The AI's orders get none (Papered). Several ended at once (a battle
    // deciding two orders) wait their turn, oldest first (NextOutcome), and a save keeps those not yet read.
    internal sealed partial class Admiralty
    {
        // An order or operation of the player's that ended this way gets its paper.
        private bool Papered(string sideId, OrderStatus status) =>
            _state.IsPlayerSide(sideId) && (status == OrderStatus.Completed || status == OrderStatus.Failed || status == OrderStatus.Lapsed || status == OrderStatus.Cancelled);

        // The player's next outcome paper to show (the oldest not yet read), or null.
        public OrderOutcome NextOutcome => _state.Outcomes.FirstOrDefault(o => _state.IsPlayerSide(o.SideId));

        // A paper read (closed): gone from the queue. (Its order's message stays in the Messages panel.)
        public void Read(OrderOutcome outcome)
        {
            if (outcome != null)
                _state.Outcomes.RemoveAll(o => o.Id == outcome.Id);
        }

        // An order on its own ended (End): `points` and `renown` what it brought or cost, as paid.
        // ((Rework G4) `career`: a Career game's, `promotion` the promotion points it brought or cost.)
        private void Paper(AdmiraltyOrder order, OrderStatus status, string why, int points, int renown, bool moot, bool career = false, int promotion = 0)
        {
            WarPlanEntry entry = order.WarPlan != 0 ? (_state.Definition.warPlan ?? new List<WarPlanEntry>()).FirstOrDefault(e => e.Key == order.WarPlanKey) : null;
            var outcome = new OrderOutcome
            {
                Id = _state.NextId(),
                SideId = order.SideId,
                OrderId = order.Id,
                Status = status,
                At = _state.Now,
                Issued = status == OrderStatus.Lapsed ? order.Offered : order.Issued,
                Title = order.Title,
                Kind = order.Kind,
                WarPlan = order.WarPlan != 0,
                WarPlanName = string.IsNullOrWhiteSpace(entry?.name) ? null : entry.name.Trim(),
                BaseId = order.BaseId,
                // ((Rework G10) The blockade that weakened a coast says what held it; one that did not says as ever.)
                Why = order.CoastCut && status == OrderStatus.Completed ? CoastDoneWhy(order) : why ?? DefaultWhy(status),
                ResultNote = order.CoastCut ? CoastResultLine : order.IsAirSupport ? AirResultLine(order) : null,
                Moot = status == OrderStatus.Lapsed && moot,
                Points = points,
                Renown = renown,
                Career = career,
                CareerPoints = promotion,
                Where = PlaceOf(order),
                RescueWill = order.Kind == OrderKind.Rescue && status == OrderStatus.Completed && WarWill.On(_state) ? Rescues.RescueWill(order.RescueCrews.Count) : 0,
                Part = order.Kind == OrderKind.SealInsertion && order.SealPart && status == OrderStatus.Completed,
            };
            Queue(outcome);
        }

        // An operation ended (EndOperation): `points` and `renown` its bonus or penalty, as paid; its phases' earnings apart.
        private void Paper(AdmiraltyOperation operation, OrderStatus status, string why, int points, int renown, bool moot, bool career = false, int promotion = 0, bool part = false)
        {
            List<AdmiraltyOrder> phases = PhasesOf(operation).ToList();
            // (The place: the phase that ended it, the one under way last; else its first.)
            AdmiraltyOrder last = phases.LastOrDefault(p => p.Status == OrderStatus.Completed || p.Status == OrderStatus.Failed || p.Status == OrderStatus.Active
                                                           || p.Status == OrderStatus.Cancelled && p.Issued != default) ?? phases.FirstOrDefault();
            var outcome = new OrderOutcome
            {
                Id = _state.NextId(),
                SideId = operation.SideId,
                OperationId = operation.Id,
                Status = status,
                At = _state.Now,
                Issued = status == OrderStatus.Lapsed || operation.Issued == default ? operation.Offered : operation.Issued,
                Title = $"Operation {operation.Name}",
                Kind = last?.Kind ?? OrderKind.Barrier,
                Template = operation.Template,
                Why = why ?? DefaultWhy(status),
                Moot = status == OrderStatus.Lapsed && moot,
                Points = points,
                Renown = renown,
                PhasePoints = phases.Where(p => p.Status == OrderStatus.Completed).Sum(p => p.RewardPoints),
                PhaseRenown = career ? 0 : phases.Where(p => p.Status == OrderStatus.Completed).Sum(p => p.RewardRenown),
                Career = career,
                CareerPoints = promotion,
                Where = last != null ? PlaceOf(last) : null,
                // ((Rework G8) A planned insertion carried out in part: SealPartOf.)
                Part = part,
            };
            // (A failed phase's own penalty as it was taken: the phase that ended it, _phaseRenown, End.) ((Rework G4) In Career the phases' lines
            // without their pay: the operation's promotion points say it.)
            // ((Rework G7) An optional phase lost: "failed. The landing went on; only this phase's reward is lost.")
            outcome.Phases.AddRange(phases.Select(p => $"Phase {p.Phase}, {PhaseName(p)}: {PhaseOutcome(p.Status)}"
                                                       + (p.Optional && p.Status != OrderStatus.Completed && phases.Any(q => q.Phase > p.Phase && q.Issued != default) ? ". The landing went on; only this phase's reward is lost"
                                                           : career || p.Kind == OrderKind.CableTap || p.SealPart ? "" : p.Status == OrderStatus.Completed ? $" (+{p.RewardPoints} points, +{p.RewardRenown} renown)"
                                                           : p.Status == OrderStatus.Failed && _phaseRenown < 0 ? $" ({_phaseRenown} renown)" : "") + "."
                                                       // ((Rework G10) A blockade that weakened the coast of its port.)
                                                       + (p.CoastCut ? $" {CoastResultLine}" : "")));
            Queue(outcome);
        }

        // Queued, with the rank its renown reached if it brings one not yet had (the rank announced, Shipyards.Promote, or told on a
        // paper still waiting: one promotion is told once).
        private void Queue(OrderOutcome outcome)
        {
            List<RankDefinition> ranks = _state.Definition.ranks != null && _state.Definition.ranks.TryGetValue(outcome.SideId, out List<RankDefinition> own) ? own : null;
            // ((Rework M1b) No renown promotion line in Career: his rank comes by promotion points, Sim/Promotions.)
            if (ranks != null && ranks.Count > 0 && !Career.On(_state))
            {
                int renown = _state.RenownOf(outcome.SideId), rank = 0;
                for (int i = 0; i < ranks.Count; i++)
                    if (renown >= ranks[i].renown)
                        rank = i;
                int had = Math.Max(_state.Ranks.TryGetValue(outcome.SideId, out int announced) ? announced : 0,
                                   _state.Outcomes.Where(o => o.SideId == outcome.SideId).Select(o => o.Rank).DefaultIfEmpty(-1).Max());
                if (rank > had)
                {
                    outcome.Rank = rank;
                    outcome.Promotion = ranks[rank].name;
                }
            }
            _state.Outcomes.Add(outcome);
        }

        // Where an order is, for the paper's Show: its area, else its base; null with neither.
        private GeoPoint? PlaceOf(AdmiraltyOrder order) => PlaceOf(_state, order);

        // ((Rework P4, B6 and B7) Shared: the game master's rhythm reads an operation's target and its phase's place the same way.)
        internal static GeoPoint? PlaceOf(CampaignState state, AdmiraltyOrder order) =>
            order.Area.Lat != 0 || order.Area.Lon != 0 ? order.Area
            : order.BaseId != null && state.Base(order.BaseId) is BaseDefinition b ? state.Position(b)
            : (GeoPoint?)null;

        // --- Why it ended ---------------------------------------------------------------------------------

        private static string DefaultWhy(OrderStatus status) => status switch
        {
            OrderStatus.Completed => "Done.",
            OrderStatus.Failed => "It was not carried out.",
            OrderStatus.Lapsed => $"No answer came within the offer's {OfferHours:0} hours.",
            _ => "What it was about is gone.",
        };

        // (An offer whose object was gone before it was answered is moot, not refused: End's and EndOperation's `moot`, OrderOutcome.Moot,
        // its paper's remark.)
        private static string LapsedWhy(bool gone) =>
            gone ? "What it was about was gone before an answer came." : $"No answer came within the offer's {OfferHours:0} hours.";

        private string BaseName(AdmiraltyOrder order) => _state.Base(order.BaseId)?.name ?? "the base";

        private static string Ships(double n, string what = "ship") => $"{n:0} {what}{(Math.Round(n) == 1 ? "" : "s")}";

        // Done (Done): what was achieved. (The enemy's groups are never named: the force, the submarine, the convoy.)
        private string DoneWhy(AdmiraltyOrder order)
        {
            double n = order.Progress;
            switch (order.Kind)
            {
                case OrderKind.Intercept:
                    return $"{Ships(n)} of the force sunk.";
                case OrderKind.HuntSubmarine:
                    return order.Required <= 1 ? "The submarine is sunk." : $"{Ships(n, "submarine")} sunk.";
                // ((Rework N4) On the lanes: tonnes; Cover lane: hours. AdmiraltyLanes.)
                case OrderKind.Interdict when order.OnLanes:
                    return $"About {Lanes.AboutTonnes(n)} of the shipping on the enemy's lanes into {BaseName(order)} sunk.";
                case OrderKind.Interdict:
                    return order.TargetId != 0 ? $"{Ships(n, "merchant")} of the enemy convoy sunk."
                        : $"{Ships(n, "merchant")} bound for {BaseName(order)} sunk.";
                case OrderKind.CoverLane:
                    return $"{char.ToUpperInvariant(LaneNameOf(order)[0])}{LaneNameOf(order).Substring(1)} covered for {order.Required} hours.";
                case OrderKind.Blockade:
                    return $"{BaseName(order)} blockaded for {order.Required} hours.";
                case OrderKind.Barrier:
                    return $"The barrier held for {order.Required} hours.";
                case OrderKind.ClearRoute:
                    return $"The convoy's route kept clear for {order.Required} hours.";
                case OrderKind.PrepareBeach:
                    return order.BeachLanded ? $"The landing went in {Landings?.BeachPlace(order.CellId)} ahead of the preparing."
                        : $"The beach {Landings?.BeachPlace(order.CellId)} is prepared: our warships held off it.";
                case OrderKind.LandBeach:
                    return $"The beachhead {Landings?.BeachPlace(order.CellId)} is established.";
                case OrderKind.DefendBase when order.TargetHulls.Count > 0 && n >= order.Required:
                    return $"{Ships(n, "landing ship")} of the landing at {BaseName(order)} sunk.";
                case OrderKind.DefendBase:
                    return order.TargetId != 0 ? $"The landing at {BaseName(order)} was broken up: {BaseName(order)} is still ours."
                        : $"{BaseName(order)} defended for {order.Required} hours.";
                case OrderKind.CapturePort:
                    return $"{BaseName(order)} is taken.";
                case OrderKind.FleetAction:
                    return $"{Ships(n, "capital ship")} of the enemy's main force sunk.";
                // ((Rework G7) The strike report's own sentence: BaseStrikes.Done.)
                case OrderKind.LandStrike:
                    return order.StrikeResult != null ? $"{Capital(order.StrikeResult)}." : $"The strike on {BaseName(order)} is done.";
                // ((Rework G11, CSAR) Who got to them, and whom they picked up.)
                case OrderKind.Rescue:
                    return RescueDoneWhy(order);
                // (Rework G10)
                case OrderKind.AirSupport:
                    return AirDoneWhy(order);
                // ((Rework G11, Ivy Bells) Who laid it, until when it is live, and what it brings.)
                case OrderKind.CableTap:
                    return TapDoneWhy(order);
                // ((Rework G8) Who put the team ashore, whether she got out, until when they watch, what the target came to.)
                case OrderKind.SealInsertion:
                    return SealDoneWhy(order);
                default:
                    return $"Done: {Progress(order)}.";
            }
        }

        // Its time run out (not undecided): where it stood.
        // ((Rework G7) A strike's: "with the runway out 12 of 24 hours".)
        // ((Rework G8) An insertion's: "with the team not ashore".)
        // (A lane to cover's: what alone counts.)
        private string TimeUpWhy(AdmiraltyOrder order) => $"Time ran out at {TimeText.At(order.Deadline)} with {(order.IsAirSupport ? AirStanding(order) : order.Kind == OrderKind.LandStrike ? StrikeStanding(order) : order.Kind == OrderKind.SealInsertion ? "the team not ashore" : Progress(order))}."
            + (order.Kind == OrderKind.CoverLane ? " Only hours on the mission Cover a lane on the ordered stretch count; being in the area on another mission does not." : "");

        // Undecided at its deadline (Undecided): withdrawn.
        private string UndecidedWhy(AdmiraltyOrder order) =>
            order.Progress > 0 ? $"The landing did not press on: {BaseName(order)} is still ours." : $"The landing never came: {BaseName(order)} is still ours.";

        // Its object gone (Gone, GoneOutcome).
        private string GoneWhy(AdmiraltyOrder order, OrderStatus outcome)
        {
            switch (order.Kind)
            {
                case OrderKind.CoverConvoy:
                    return "The convoy was lost before it could arrive.";
                case OrderKind.DefendBase:
                    return outcome == OrderStatus.Completed ? $"The landing force is gone: {BaseName(order)} is still ours." : $"{BaseName(order)} fell to the enemy.";
            }
            if (outcome == OrderStatus.Completed)
                return order.Kind switch
                {
                    OrderKind.HuntSubmarine => "The submarine is gone, sunk by us.",
                    OrderKind.Interdict => $"The enemy convoy is gone, {Ships(order.Progress, "merchant")} of it sunk by us.",
                    _ => $"The force is gone, {Ships(order.Progress)} of it sunk by us.",
                };
            // ((Rework G7) A land site's ground, base or corps gone.)
            if (order.IsSite)
                return SiteGoneWhy(order) ?? "What it was about is gone.";
            // ((Rework G10))
            if (order.IsAirSupport)
                return $"The {order.SiteName} is no longer being fought: there is nothing left to support there.";
            // ((Rework G8))
            if (order.Kind == OrderKind.SealInsertion)
                return $"{BaseName(order)} is no longer the enemy's: there is nothing left to go in for.";
            // ((1.0.1 orders) A fleet action's target ships all sunk, not enough of them by us: Gone.)
            if (order.Kind == OrderKind.FleetAction && order.TargetHulls.Count > 0 && _state.TaskForces.Any(t => t.Id == order.TargetId))
                return order.Progress > 0 ? $"Its capital ships are all sunk, {Ships(order.Progress)} of them by us: the order is withdrawn, nothing lost."
                    : "Its capital ships are all sunk, none of them by our hand: the order is withdrawn, nothing lost.";
            if (order.TargetId != 0 && _state.TaskForces.All(t => t.Id != order.TargetId))
                return "The group it was about is gone (sunk by others, or broken up), none of it by our hand.";
            if (order.BaseId != null && _state.OwnerOf(order.BaseId) == order.SideId)
                return $"{BaseName(order)} is ours now: there is nothing left to do there.";
            // ((Rework N5) A lane raid whose port no enemy lane runs into any more: Gone.)
            if (order.Kind == OrderKind.Interdict && order.OnLanes)
                return $"No enemy lane runs into {BaseName(order)} any more: the raid is withdrawn"
                       + (order.Progress > 0 ? $", about {Lanes.AboutTonnes(order.Progress)} sunk on them by then." : ".");
            return "What it was about is gone.";
        }

        private string TurnedHomeWhy(AdmiraltyOrder order) =>
            $"{(_state.TaskForces.FirstOrDefault(t => t.Id == order.TargetId)?.Name ?? "The convoy").Split(':')[0]} turned for home: the port it was bound for was lost.";

        // An operation's phase by what it is: "barrier south of Okinawa" (its title past the operation's name).
        private static string PhaseName(AdmiraltyOrder phase) =>
            phase.Title == null ? "" : phase.Title.Substring(phase.Title.IndexOf(':') + 1).Trim();

        private static string PhaseOutcome(OrderStatus status) => status switch
        {
            OrderStatus.Completed => "done",
            OrderStatus.Failed => "failed",
            OrderStatus.Lapsed => "never begun",
            OrderStatus.Declined => "never begun",
            OrderStatus.Cancelled => "withdrawn",
            OrderStatus.Active => "under way",
            _ => "to come",
        };

        // An operation done: all its phases, or (some dropped as moot, NextPhase, or cut short by a capture, OnCaptured) how many.
        private string PhasesDone(AdmiraltyOperation operation)
        {
            List<AdmiraltyOrder> phases = PhasesOf(operation).ToList();
            int done = phases.Count(p => p.Status == OrderStatus.Completed);
            // ((Rework G7) "Its strike phase failed and the landing went on".)
            if (phases.FirstOrDefault(p => p.Optional && p.Status != OrderStatus.Completed) is AdmiraltyOrder lost && done == phases.Count - 1)
                return $"Its strike phase {(lost.Status == OrderStatus.Failed ? "failed" : "was withdrawn")} and the landing went on";
            return done == phases.Count ? "All its phases done"
                : $"Its object met with {done} of its {phases.Count} phases done, the {(phases.Count - done == 1 ? "other" : "others")} no longer needed";
        }

        // --- Wording by side ------------------------------------------------------------------------------

        // Who orders the side's fleets, as the papers say it (0.25: Red Tide's player is red): a side with Soviet or Chinese forces
        // answers to "the Main Naval Staff", any other to "the Admiralty" (as its code words, CodeNamesOf).
        public static string StaffOf(SideDefinition side) =>
            side != null && side.nations.Any(n => n == "Soviet" || n == "China") ? "the Main Naval Staff" : "the Admiralty";
    }
}
