using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework G10, stage C) The Front support operation (OperationTemplate.FrontSupport), on a land front being fought, from the planner (AdmiraltyPlans) and on the
    // board only when a front of ours is being pushed back (FrontSupportOffer):
    // - two phases: cut the rail that feeds the front (the land site order G10a made, flown as the plain rail strike), then air support (stage B's order: a squadron put on the front in AIR OPS); where
    //   no junction would starve anything, air support alone, with that variant's own words;
    // - each target is picked as its phase begins (PickFrontPhase, from NextPhase): a junction written at the draft would be stale days later, and Accept cancels an operation with a phase Gone. None left, or out of
    //   reach, or the front no longer fought: that phase is dropped, said, at no cost, and the operation goes on without it, never failing for it. Phase 2's reach can't be known at the superior's answer: looked at as it
    //   begins, and "out of reach" as a phase begins is by range and type, whatever the aircraft are doing then (CouldReach): the flight that has just cut the rail is still in the air, and the phase has days to go;
    // - what can reach it now is counted in aircraft on the front's reach (Estimate), so that a Career superior answers on what could really be there.
    // Worked out on clicks and as phases begin, never each step: RailsFeeding recounts the rail once per candidate node.
    internal sealed partial class Admiralty
    {
        // The board's line: what brought the staff to it.
        private static string PushedBackWhy(string front) => $"Our line on the {front} has gone back two days running.";

        // A fought front, not won.
        private bool FrontStillFought(string frontId) => FoughtFronts().Contains(frontId) && _state.Fronts.Front(frontId)?.WonBy == null;

        // An air support order on this front, offered, under way or an operation's to come (`but`: that one left out).
        private bool AirOrdered(string frontId, AdmiraltyOrder but = null) =>
            Ours.Any(o => o != but && o.IsAirSupport && o.SiteFrontId == frontId && (Open(o.Status) || o.Status == OrderStatus.Pending));

        // The enemy's junctions feeding this front that something of his could reach (by range and type, whatever it is doing now: StrikeCouldReach), the one that most starves it first: as the staff's own rail orders
        // are found, for one front alone.
        private List<LandSitePlace> RailsFeeding(string sideId, string frontId)
        {
            var found = new List<LandSitePlace>();
            if (LandWar == null)
                return found;
            var search = new SiteSearch { SideId = sideId, Fought = new HashSet<string>(StringComparer.Ordinal) { frontId } };
            RailJunctions(search, found, (at, front) => front != null || StrikeCouldReach(sideId, at));
            return found;
        }

        // --- The planner ----------------------------------------------------------------------------------------------------------------------

        // A front as the planner lists it: its name, its middle, what can reach it, and whether a junction would starve anything there. Null: no line to fly to.
        private PlanTarget FrontPlanTarget(string sideId, string frontId, string key)
        {
            if (Support == null || LandWar == null || !(AirSupportOrder(frontId, sideId) is AdmiraltyOrder air))
                return null;
            return new PlanTarget
            {
                Key = key, Name = LandWar.FrontName(frontId), At = air.Area, FrontId = frontId, StrikeKind = LandTargetKind.AirSupport, Reach = StrikeReachOf(air), RailFeeds = RailsFeeding(sideId, frontId).Count > 0,
            };
        }

        // The fronts being fought and not another air support order's already.
        private IEnumerable<PlanTarget> FrontPlanTargets(string sideId)
        {
            foreach (string front in FoughtFronts().Where(f => !AirOrdered(f) && _state.Fronts.Front(f)?.WonBy == null).OrderBy(f => f, StringComparer.Ordinal))
                if (FrontPlanTarget(sideId, front, $"front:{front}") is PlanTarget target)
                    yield return target;
        }

        // The operation on a front: `rail`, a phase cutting its rail first; `board`, the staff's words. Null: no line to fly to.
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? FrontSupportOn(string frontId, string sideId, bool rail, bool board)
        {
            if (!(AirSupportOrder(frontId, sideId) is AdmiraltyOrder air))
                return null;
            string front = air.SiteName;
            air.PickedAsItBegins = true;
            var phases = new List<AdmiraltyOrder>();
            if (rail)
                phases.Add(RailPhase(air));
            phases.Add(Lowered(air));
            if (!rail)
                return (new AdmiraltyOperation
                {
                    Summary = $"fly air support over the {front}: no rail junction there would starve anything, so it is air support alone.",
                    BonusPoints = OnePhaseBonusPoints, BonusRenown = OnePhaseBonusRenown, PenaltyRenown = OnePhasePenaltyRenown,
                }, phases);
            return (new AdmiraltyOperation
            {
                Summary = $"cut the rail that feeds the {front}, then fly air support over it" + (board ? ". Each target is picked as its phase begins." : $": {FrontEffects.AirFull} strike aircraft take {100 * FrontEffects.AirMost:0} % off the enemy there."),
                BonusPoints = 80, BonusRenown = 50, PenaltyRenown = 30,
            }, phases);
        }

        // The rail phase before it has a junction: the front's, its place the middle of the line (the draft's chart, the offer's).
        private AdmiraltyOrder RailPhase(AdmiraltyOrder air) => new AdmiraltyOrder
        {
            Kind = OrderKind.LandStrike,
            StrikeTarget = LandTargetKind.RailJunction,
            PickedAsItBegins = true,
            SideId = air.SideId,
            Title = $"cut the rail that feeds the {air.SiteName}",
            Briefing = $"Land one strike of {DepotStrikes.MinWeight:0} or more on the rail junction that most feeds the {air.SiteName}, picked as this phase begins, within {LandStrikeDays:0} days: {StrikeEnough(LandTargetKind.RailJunction, air.SideId)}.",
            DurationHours = LandStrikeDays * 24,
            Area = air.Area,
            AreaNm = air.AreaNm,
            AreaEastNm = air.AreaEastNm,
            Required = (int)DepotStrikes.MinWeight,
            RewardPoints = 50,
            RewardRenown = 40,
            SiteName = air.SiteName,
            SiteType = "rail junction",
            SiteFrontId = air.SiteFrontId,
            SiteHolder = air.SiteHolder,
        };

        // A staff offer's own front, to change it: its type's draft on it (AdmiraltyPlans.ChangeDraft). Null: the front has no line any more.
        private PlanTarget FrontOfferTarget(AdmiraltyOperation operation) =>
            PhasesOf(operation).LastOrDefault()?.SiteFrontId is string front ? FrontPlanTarget(operation.SideId, front, "offer") : null;

        // (The planner's STAFF ESTIMATE.)
        public static string FrontEstimate(StrikeReach reach) => reach == null || !reach.Any ? "Nothing of yours can reach the front now."
            : $"{reach.Aircraft} aircraft can reach the front; {FrontEffects.AirFull} strike aircraft give the full {100 * FrontEffects.AirMost:0} %.";

        // (("A bit of role play" as every answer) A front plan's answer: what it says to do, by his temper. Refused, as any plan's.
        private string FrontReply(bool approved, PlanDraft draft)
        {
            string front = $"the {LandSites.FrontPhrase(draft.Target.Name)}";
            if (!approved)
                return Reply(false, draft.Operation.Summary, front, draft.Warning, draft.InReach < draft.Needed);
            string name = NextName(draft.Operation.SideId);
            string task = draft.Phases.Count > 1 ? $"Cut the rail that feeds {front}, then keep your squadron over it" : $"Keep your squadron over {front}";
            var voice = new Voice("plan", Story.Hash($"{front}:{_state.Now:yyyyMMddHH}"));
            return Temper() switch
            {
                "bold" => voice.Pick("yes", $"Approved, and about time. {task}, and go in hard.", $"Approved. That's the spirit. {task}."),
                "careful" => $"Your plan for Operation {name} is approved. {task}. Mind what it costs in fuel and aircraft. Good hunting.",
                "sharp" => voice.Pick("yes", $"Approved. {task}. I expect results, not reports.", $"Fine. {task}. Don't make me regret it."),
                "staff" => $"Your plan for Operation {name} is approved. {task}.",
                _ => $"Your plan for Operation {name} is approved. {task}. Good hunting.",
            };
        }

        // --- As a phase begins ------------------------------------------------------------------------------------------------------------------

        // A phase fitted to the front as it stands now, as it begins; why it can't be (null: it is), to follow "dropped, ".
        private string PickFrontPhase(AdmiraltyOrder phase)
        {
            LandFronts war = LandWar;
            string front = LandSites.FrontPhrase(war?.FrontName(phase.SiteFrontId) ?? phase.SiteName);
            if (war == null || Support == null || !FrontStillFought(phase.SiteFrontId))
                return $"the {front} is no longer being fought";
            // (Fought again since a watch flagged it (TidySites): the flag's stale, and Gone would call the operation off at the next step.)
            phase.SiteFrontOver = false;
            return phase.IsAirSupport ? PickAirPhase(phase, front) : PickRailPhase(phase, front);
        }

        // ((Phase 2's reach is unknown at the superior's answer: it is tested as the phase begins) Its circle where the line is now, and whether anything of his could reach it.
        // (Not Fits, which counts what is ready this minute: the only wing in reach may be the one still out cutting the rail for this operation, or in its cooldown, and the phase has its 5 days to put a squadron on the front.)
        private string PickAirPhase(AdmiraltyOrder phase, string front)
        {
            if (AirOrdered(phase.SiteFrontId, phase))
                return $"an air support order already runs on the {front}";
            List<LandCell> line = Support.Line(phase.SiteFrontId);
            if (line.Count == 0)
                return $"the {front} is no longer being fought";
            PlaceOnLine(phase, line);
            return AirCouldReach(phase) ? null : $"nothing of yours can reach the {front} now";
        }

        // The junction that most starves the front now, in reach, not another order's: what the phase is about from here on, written as the staff's own rail order would be.
        private string PickRailPhase(AdmiraltyOrder phase, string front)
        {
            LandSitePlace site = RailsFeeding(phase.SideId, phase.SiteFrontId).FirstOrDefault(s => !Ours.Any(o => o != phase && o.IsRailSite && o.SiteRailId == s.RailId && Open(o.Status)));
            if (site == null)
                return $"no junction feeding the {front} is left to cut or in reach";
            var (chip, _, why) = FrontTie(phase.SideId, site);
            AdmiraltyOrder fitted = LandSiteOrder(site, chip, why);
            phase.Title = $"{OperationOf(phase)?.Name} phase {phase.Phase}: {Lower(fitted.Title)}";
            // (Its time left as the type's: the order's own "within 5 days", not "within 120 h".)
            phase.Briefing = phase.DurationHours == fitted.DurationHours ? fitted.Briefing : Retimed(fitted.Briefing, phase.DurationHours);
            phase.Area = fitted.Area;
            phase.AreaNm = fitted.AreaNm;
            phase.AreaEastNm = 0;
            phase.StrikeChip = fitted.StrikeChip;
            phase.StrikeWhy = fitted.StrikeWhy;
            phase.SiteName = fitted.SiteName;
            phase.SiteType = fitted.SiteType;
            phase.SiteBy = fitted.SiteBy;
            phase.SiteEffect = fitted.SiteEffect;
            phase.SiteDid = fitted.SiteDid;
            phase.SiteHolder = fitted.SiteHolder;
            phase.SiteRailId = fitted.SiteRailId;
            return null;
        }

        // --- The board --------------------------------------------------------------------------------------------------------------------------

        // (("Our line on the Korea front has gone back two days running") Being pushed back: in each of the last two days the enemy took more of the front's cells than we did.
        internal bool BeingPushedBack(string frontId, string sideId)
        {
            DateTime now = _state.Now, dayAgo = now.AddHours(-24), twoDaysAgo = now.AddHours(-48);
            int oursLast = 0, oursBefore = 0, theirsLast = 0, theirsBefore = 0;
            foreach (FrontTally tally in _state.Fronts.Tallies)
            {
                if (tally.FrontId != frontId || tally.Hour < twoDaysAgo)
                    continue;
                bool last = tally.Hour >= dayAgo;
                if (tally.SideId == sideId)
                {
                    if (last)
                        oursLast += tally.Cells;
                    else
                        oursBefore += tally.Cells;
                }
                else if (last)
                    theirsLast += tally.Cells;
                else
                    theirsBefore += tally.Cells;
            }
            return theirsLast > oursLast && theirsBefore > oursBefore;
        }

        // ((The operation also comes on the board when one of his fronts is being pushed back, and only then) On the first such front his command can reach, none of it another air support order's, nor
        // turned down lately, its aircraft no longer counting there: effects of the same kind don't stack. Asked as a board is drawn.
        private (AdmiraltyOperation, List<AdmiraltyOrder>)? FrontSupportOffer(SideView view)
        {
            string side = view.SideId;
            if (Support == null || LandWar == null)
                return null;
            foreach (string front in FoughtFronts().Where(f => BeingPushedBack(f, side) && _state.Fronts.Front(f)?.WonBy == null).OrderBy(f => f, StringComparer.Ordinal))
            {
                if (AirOrdered(front) || Support.AircraftOver(side, front) > 0 || Ours.Any(o => o.IsAirSupport && o.SiteFrontId == front && o.OperationId != 0 && (o.Status == OrderStatus.Declined || o.Status == OrderStatus.Lapsed) && (_state.Now - o.Offered).TotalHours < DeclinedMemoryHours))
                    continue;
                AdmiraltyOrder probe = AirSupportOrder(front, side);
                if (probe == null || !Fits(probe))
                    continue;
                if (!(FrontSupportOn(front, side, RailsFeeding(side, front).Count > 0, board: true) is { } plan))
                    continue;
                plan.Item2.Last().StrikeWhy = PushedBackWhy(probe.SiteName);
                return plan;
            }
            return null;
        }

        // (The line under an operation's phases on offer: what each asks of him.)
        public string FrontPhasesNote(AdmiraltyOperation operation) => operation?.Template != OperationTemplate.FrontSupport || operation.Status != OrderStatus.Offered ? null
            : operation.Phases.Count > 1 ? "Phase 1 is an order to strike the rail junction; phase 2 asks for a squadron on the front, put there in AIR OPS."
            : "It asks for a squadron on the front, put there in AIR OPS.";

        // (What held a port blockaded that weakened its coast.)
        private string CoastDoneWhy(AdmiraltyOrder order) => $"{HoldWarships} warships held within {BlockadeNm:0} nm of {BaseName(order)} for {order.Required} hours.";
    }
}
