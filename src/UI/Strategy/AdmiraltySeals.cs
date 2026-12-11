using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework G8) A SEAL insertion's own lines in the Orders view and the planner, in the blocks the cable tap and the land
    // strike already have: the card's place and chips, the briefing's TARGET, WHAT THE TEAM BRINGS, WHO CAN REACH IT and HOW, its facts, the PART row in Recent; the planner's
    // live tile, its rows, THE STAFF'S TARGET THERE and its facts. The words are Core's (Sim/AdmiraltySeal) wherever Core has them.)
    public sealed partial class OrderBrief
    {
        // (The tap's head, the block's first owner.)
        internal const string TapTellsHead = "WHAT THE TAP TELLS YOU, FOR 7 DAYS";
        private string _tellsHead = TapTellsHead;
        public string TellsHead { get => _tellsHead; internal set => Set(ref _tellsHead, value ?? ""); }
    }

    public sealed partial class PlanCard
    {
        private string _staffTarget = "";
        private Visibility _staffTargetVisibility = Visibility.Collapsed, _comingVisibility = Visibility.Collapsed;
        // The staff's target at the base an insertion is planned on.
        public string StaffTarget { get => _staffTarget; internal set => Set(ref _staffTarget, value ?? ""); }
        public Visibility StaffTargetVisibility { get => _staffTargetVisibility; internal set => Set(ref _staffTargetVisibility, value); }
        // The coming row: not drawn at all once no special operation is left to come.
        public Visibility ComingVisibility { get => _comingVisibility; internal set => Set(ref _comingVisibility, value); }
    }

    public sealed partial class AdmiraltyViewModel
    {
        private const string SealBoatChip = "A submarine alone, not a missile boat", SealPlayedChip = "Played, never auto-resolved";
        internal const string SealNoCoast = "No submarine of yours can reach an enemy coast with a spot off it in time.";

        // ---- The Orders view ----

        // The offer's card: off which base, the staff's tie and the rule as chips, the reward points first.
        private void FillSealOffer(OrderCard card, AdmiraltyOrder order)
        {
            CampaignState state = _sim.State;
            card.Situation = $"Off {state.Base(order.BaseId)?.name ?? "the coast"} · up to {AdmiraltyList.Takes(order.DurationHours)}";
            card.Chips = new[] { order.StrikeChip, SealBoatChip, SealPlayedChip }.Where(chip => chip != null).ToList();
            if (!Career.On(state))
                card.Reward = $"+{order.RewardPoints} points · +{order.RewardRenown} renown";
        }

        // Carried out in part (the team went, the boat was lost), an order or a planned one: PART in Recent.
        private bool SealPart(AdmiraltyOrder order, AdmiraltyOperation operation) =>
            order != null ? order.Kind == OrderKind.SealInsertion && order.SealPart && order.Status == OrderStatus.Completed
            : operation != null && operation.Template == OperationTemplate.SealInsertion && operation.Status == OrderStatus.Completed
              && _sim.Admiralty.PhasesOf(operation).Any(p => p.Kind == OrderKind.SealInsertion && p.SealPart);

        // A planned insertion's one phase: its briefing is an order's.
        private AdmiraltyOrder PlannedSealPhase(AdmiraltyOperation operation) =>
            operation?.Template == OperationTemplate.SealInsertion ? _sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Kind == OrderKind.SealInsertion) : null;

        // The briefing's blocks, laid out as the tap's: the target, what the team brings, who can reach it (weighed as it is opened, then at most hourly), how.
        private void FillSealBrief(CampaignState state, AdmiraltyOrder order, bool offered)
        {
            OrderBrief b = Brief;
            Admiralty admiralty = _sim.Admiralty;
            if (b.CrewsVisibility != Visibility.Collapsed)
            {
                b.CrewsVisibility = Visibility.Collapsed;
                b.Crews.Clear();
            }
            b.ChartCaption = "Where the team goes in";
            if (order.OperationId != 0)
                b.Kind = $"{AdmiraltyList.OperationTag} · {OrderBriefing.TemplateName(OperationTemplate.SealInsertion)} · your plan, under way";
            else if (Career.On(state) && Career.SuperiorName(state) is string superior)
                b.Kind = $"{AdmiraltyList.KindTag(order.Kind)} · from {superior}";
            b.EffectHead = "TARGET";
            b.Effect = Admiralty.SealTargetWords(order) ?? "";
            b.EffectVisibility = b.Effect.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            // (As a land strike's: only on offer, and only when the staff gave one.)
            b.Why = offered ? order.StrikeWhy ?? "" : "";
            b.WhyVisibility = b.Why.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            b.PhasesNote = "";
            b.PhasesNoteVisibility = Visibility.Collapsed;
            b.TellsHead = $"WHAT THE TEAM BRINGS, FOR {Admiralty.SealReconDays:0} DAYS";
            b.Tells = Admiralty.SealTells;
            b.TellsVisibility = Visibility.Visible;
            b.How = Admiralty.SealHow;
            b.HowNote = Admiralty.SealHowNote;
            b.HowVisibility = Visibility.Visible;
            b.ReachVisibility = Visibility.Visible;
            if (!_reachSignature.Begin().Add(order.Id).Add((int)order.Status).Add(state.Now.Ticks / System.TimeSpan.TicksPerHour).Changed())
                return;
            Built("who can reach it");
            List<Admiralty.RescueForce> forces = admiralty.SealReach(order);
            Replace(b.Reach, forces.Take(ReachShown).Select(f => new ReachRow
            {
                From = f.Group.Name,
                What = $"{(f.Group.Ships.FirstOrDefault(s => _sim.Catalog.IsSubmarine(s.UnitIni)) ?? f.Group.Ships[0]).Name} at {f.Group.SpeedKnots:0} kn",
                Distance = f.InRing ? "in the ring" : $"{f.Nm.ToString("N0", CultureInfo.InvariantCulture)} nm · about {System.Math.Max(1, System.Math.Ceiling(f.Hours)):0} h",
            }).ToList());
            b.ReachNote = forces.Count == 0 ? "No submarine of yours can reach it in time now." : forces.Count > ReachShown ? $"And {forces.Count - ReachShown} more." : "";
            b.ReachNoteVisibility = b.ReachNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Its facts on offer: the reward points first, and when the next can come. Under way (and a planned one) as any order's.
        private static void SealFacts(CampaignState state, List<FactLine> facts, AdmiraltyOrder order, bool offered)
        {
            if (order.OperationId != 0 || !offered)
                return;
            if (!Career.On(state))
                SetFact(facts, "REWARD", $"+{order.RewardPoints} points · +{order.RewardRenown} renown");
            facts.Add(Fact("Next insertion", $"not for {Admiralty.SealGapDays:0} days after this one ends", null));
        }

        // ---- The planner ----

        // Its tile off: "not now" while one is open or the week after the last runs (Core's reason), else no coast in reach.
        private void FillSealTileOff(PlanTypeTile tile)
        {
            if (_sim.Admiralty.SealPlanRefused() is string refused)
            {
                tile.Count = "not now";
                tile.Tip = refused;
            }
        }

        // The base's kind beside its name in the rows.
        private string SealRowNote(PlanTarget target) => _sim.State.Base(target.BaseId) is BaseDefinition b ? $"  {BaseInspection.Kind(b)}" : "";

        // Its boats in time, "1 submarine", "2 submarines".
        private static string SealInTime(int boats) => boats == 1 ? "1 submarine" : $"{boats} submarines";

        // Where a target's pin stands on the draft's chart: an insertion's at its base (the ring lies off it), any other's at the target.
        private GeoPoint PinAt(PlanTargetRow row) =>
            row.Draft?.Template == OperationTemplate.SealInsertion && _sim.State.Base(row.Target.BaseId) is BaseDefinition b ? _sim.State.Position(b) : row.Target.At;

        // The draft's staff's target block.
        private void FillSealDraft(PlanCard card, PlanDraft d)
        {
            string target = d?.Template == OperationTemplate.SealInsertion ? Admiralty.SealTargetWords(d.Phases.FirstOrDefault()) : null;
            card.StaffTarget = target ?? "";
            card.StaffTargetVisibility = target != null ? Visibility.Visible : Visibility.Collapsed;
        }

        // Its facts: the reward with the eyes ashore, one at a time, and the boats in reach by name.
        private void FillSealPlanFacts(CampaignState state, PlanCard card, PlanDraft d, int points, int renown)
        {
            string eyes = $"{Admiralty.SealReconDays:0} days of eyes ashore";
            card.Reward = Career.On(state) ? $"+{Admiralty.OperationPoints} promotion points · {eyes}" : $"+{points * Admiralty.RewardMultiplier} points · +{renown * Admiralty.RewardMultiplier} renown · {eyes}";
            card.Stakes = $"One at a time, the next not for {Admiralty.SealGapDays:0} days";
            AdmiraltyOrder phase = d.Phases.FirstOrDefault();
            Admiralty.RescueForce nearest = phase == null ? null : _sim.Admiralty.SealReach(phase).FirstOrDefault();
            string who = nearest == null ? "" : nearest.InRing ? $" ({nearest.Group.Name}, there now)" : $" ({nearest.Group.Name}, about {System.Math.Max(1, System.Math.Ceiling(nearest.Hours)):0} h)";
            card.Estimate = $"{d.InReach} of your submarines can be there in time{who}; one is enough.";
        }
    }
}
