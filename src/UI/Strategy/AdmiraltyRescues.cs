using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework G11, CSAR) A rescue's own lines in the Orders view: the card's clock, the briefing's IN THE WATER, WHO CAN
    // REACH IT and HOW, and its facts in place of an order's deadline and penalty.)
    public sealed partial class OrderBrief
    {
        private Visibility _crewsVisibility = Visibility.Collapsed, _tellsVisibility = Visibility.Collapsed;
        private string _tells = "";
        public ObservableCollection<ReachRow> Crews { get; } = new ObservableCollection<ReachRow>();
        public Visibility CrewsVisibility { get => _crewsVisibility; internal set => Set(ref _crewsVisibility, value); }
        // ((Rework G11, Ivy Bells) A cable tap's WHAT THE TAP TELLS YOU.)
        public string Tells { get => _tells; internal set => Set(ref _tells, value); }
        public Visibility TellsVisibility { get => _tellsVisibility; internal set => Set(ref _tellsVisibility, value); }
    }

    public sealed partial class AdmiraltyViewModel
    {
        // The nearest enemy known near the crews, weighed with who can reach them (hourly at most: the briefing is told again each minute).
        private string _rescueEnemy = "";
        private const int ReachShown = 5;

        // The offer's card.
        private void FillRescueOffer(OrderCard card, AdmiraltyOrder order)
        {
            CampaignState state = _sim.State;
            card.Situation = $"{Rescues.CrewsWord(order.RescueCrews.Count)} adrift · they last {AdmiraltyList.Left((order.OfferLapses - state.Now).TotalHours)} more";
            card.Chips = new List<string> { $"After the battle of {TimeText.At(order.Offered, state.Now)}", "Any ship or submarine" };
            if (Career.On(state))
                card.Reward = $"+{Admiralty.OrderPoints} promotion points";
        }

        // A cable tap's card.
        private void FillTapOffer(OrderCard card, AdmiraltyOrder order)
        {
            CampaignState state = _sim.State;
            card.Situation = $"{state.Definition.cableTap?.sea ?? "At sea"} · up to {AdmiraltyList.Takes(order.DurationHours)}";
            card.Chips = new List<string> { "Any submarine but a missile boat", $"{Ordinal(state.CableTap.Used + 1)} of {Admiralty.CableTapsAWar} this war" };
            card.Reward = Career.On(state) ? $"+{Admiralty.OrderPoints} promotion points" : "The intelligence";
        }

        // The briefing's own lines; false: not a rescue nor a tap, their blocks hidden.
        private bool FillRescueBrief(CampaignState state, AdmiraltyOrder order, bool offered)
        {
            OrderBrief b = Brief;
            if (order?.Kind != OrderKind.CableTap && order?.Kind != OrderKind.SealInsertion && b.TellsVisibility != Visibility.Collapsed)
            {
                b.TellsVisibility = Visibility.Collapsed;
                b.Tells = "";
            }
            if (order?.Kind == OrderKind.CableTap)
            {
                FillTapBrief(state, order);
                return true;
            }
            // ((Rework G8) An insertion's, in the tap's blocks: AdmiraltySeals.cs.)
            if (order?.Kind == OrderKind.SealInsertion)
            {
                FillSealBrief(state, order, offered);
                return true;
            }
            if (order?.Kind != OrderKind.Rescue)
            {
                if (b.CrewsVisibility != Visibility.Collapsed)
                {
                    b.CrewsVisibility = Visibility.Collapsed;
                    b.Crews.Clear();
                }
                return false;
            }
            Admiralty admiralty = _sim.Admiralty;
            bool career = Career.On(state);
            b.ChartCaption = "Where the crews are";
            if (career && Career.SuperiorName(state) is string superior)
                b.Kind = $"{AdmiraltyList.KindTag(order.Kind)} · from {superior}";
            b.Effect = "";
            b.EffectVisibility = Visibility.Collapsed;
            b.Why = "";
            b.WhyVisibility = Visibility.Collapsed;
            b.PhasesNote = "";
            b.PhasesNoteVisibility = Visibility.Collapsed;
            b.How = Admiralty.RescueHow;
            b.HowNote = Admiralty.RescueHowNote;
            b.HowVisibility = Visibility.Visible;
            b.ReachVisibility = Visibility.Visible;
            b.CrewsVisibility = Visibility.Visible;
            if (!_reachSignature.Begin().Add(order.Id).Add((int)order.Status).Add(state.Now.Ticks / System.TimeSpan.TicksPerHour).Changed())
                return true;
            Built("who can reach them");
            // (Crews of one type and one flight as one row: a big battle's list stays short.)
            Replace(b.Crews, order.RescueCrews.GroupBy(c => (c.Name, c.Whose)).Select(g => new ReachRow
            {
                From = g.Count() > 1 ? $"{g.Key.Name} × {g.Count()}" : g.Key.Name,
                What = g.Key.Whose,
                Distance = career ? "" : $"+{g.Sum(c => c.Points)} points",
            }).ToList());
            List<Admiralty.RescueForce> forces = admiralty.RescueReach(order);
            // (The nearest few: in the opening weeks nearly a whole fleet can be in reach.)
            Replace(b.Reach, forces.Take(ReachShown).Select(f => new ReachRow
            {
                From = f.Group.Name,
                What = $"{(f.Group.Ships.Count == 1 ? "1 ship" : $"{f.Group.Ships.Count} ships")} at {f.Group.SpeedKnots:0} kn",
                Distance = f.InRing ? "in the ring" : $"{f.Nm.ToString("N0", CultureInfo.InvariantCulture)} nm · about {System.Math.Max(1, System.Math.Ceiling(f.Hours)):0} h",
            }).ToList());
            b.ReachNote = forces.Count == 0 ? "Nothing of yours can reach them in time now." : forces.Count > ReachShown ? $"And {forces.Count - ReachShown} more." : "";
            b.ReachNoteVisibility = b.ReachNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _rescueEnemy = admiralty.RescueEnemySeen(order) ?? $"none known within {Rescues.RescueEnemyNm:0} nm";
            return true;
        }

        // A planned tap's one phase: its briefing is an order's. ((Rework G8) A planned insertion's too.)
        private AdmiraltyOrder PlannedTapPhase(AdmiraltyOperation operation) =>
            operation?.Template == OperationTemplate.CableTap ? _sim.Admiralty.PhasesOf(operation).FirstOrDefault(p => p.Kind == OrderKind.CableTap) : PlannedSealPhase(operation);

        // A cable tap's own lines.
        private void FillTapBrief(CampaignState state, AdmiraltyOrder order)
        {
            OrderBrief b = Brief;
            Admiralty admiralty = _sim.Admiralty;
            if (b.CrewsVisibility != Visibility.Collapsed)
            {
                b.CrewsVisibility = Visibility.Collapsed;
                b.Crews.Clear();
            }
            b.ChartCaption = "Where the cable runs";
            b.TellsHead = OrderBrief.TapTellsHead;
            if (order.OperationId != 0)
                b.Kind = $"{AdmiraltyList.OperationTag} · {OrderBriefing.TemplateName(OperationTemplate.CableTap)} · your plan, under way";
            else if (Career.On(state) && Career.SuperiorName(state) is string superior)
                b.Kind = $"{AdmiraltyList.KindTag(order.Kind)} · from {superior}";
            b.Effect = "";
            b.EffectVisibility = Visibility.Collapsed;
            b.Why = "";
            b.WhyVisibility = Visibility.Collapsed;
            b.PhasesNote = "";
            b.PhasesNoteVisibility = Visibility.Collapsed;
            b.Tells = Admiralty.TapTellsFor(state, order.SideId);
            b.TellsVisibility = Visibility.Visible;
            b.How = Admiralty.TapHow;
            b.HowNote = Admiralty.TapHowNote;
            b.HowVisibility = Visibility.Visible;
            b.ReachVisibility = Visibility.Visible;
            if (!_reachSignature.Begin().Add(order.Id).Add((int)order.Status).Add(state.Now.Ticks / System.TimeSpan.TicksPerHour).Changed())
                return;
            Built("who can reach it");
            List<Admiralty.RescueForce> forces = admiralty.TapReach(order);
            Replace(b.Reach, forces.Take(ReachShown).Select(f => new ReachRow
            {
                From = f.Group.Name,
                What = $"{f.Group.Ships.First(s => _sim.Catalog.IsSubmarine(s.UnitIni)).Name} at {f.Group.SpeedKnots:0} kn",
                Distance = f.InRing ? "in the ring" : $"{f.Nm.ToString("N0", CultureInfo.InvariantCulture)} nm · about {System.Math.Max(1, System.Math.Ceiling(f.Hours)):0} h",
            }).ToList());
            b.ReachNote = forces.Count == 0 ? "No submarine of yours can reach it in time now." : forces.Count > ReachShown ? $"And {forces.Count - ReachShown} more." : "";
            b.ReachNoteVisibility = b.ReachNote.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Its facts, in place of a deadline and a penalty.
        private void RescueFacts(CampaignState state, List<FactLine> facts, AdmiraltyOrder order, bool offered)
        {
            // ((Rework G11, Ivy Bells) A tap's: what it pays, and which of the war's three it is.)
            if (order?.Kind == OrderKind.CableTap)
            {
                SetFact(facts, "REWARD", Career.On(state) ? $"+{Admiralty.OrderPoints} promotion points · {Admiralty.TapReward.ToLowerInvariant()}" : Admiralty.TapReward);
                SetFact(facts, "IF FAILED", "nothing");
                if (offered)
                    SetFact(facts, "IF DECLINED", "no cost");
                facts.Add(Fact("This war", $"{Ordinal(offered ? state.CableTap.Used + 1 : state.CableTap.Used)} of {Admiralty.CableTapsAWar}, {Admiralty.CableGapDays:0} days apart", null));
                return;
            }
            // ((Rework G8) A SEAL insertion's.)
            if (order?.Kind == OrderKind.SealInsertion)
            {
                SealFacts(state, facts, order, offered);
                return;
            }
            if (order?.Kind != OrderKind.Rescue)
                return;
            facts.Clear();
            Admiralty admiralty = _sim.Admiralty;
            double left = (order.OfferLapses - state.Now).TotalHours;
            string will = WarWill.On(state) ? $" · war will +{Rescues.RescueWill(order.RescueCrews.Count).ToString("0.#", CultureInfo.InvariantCulture)}" : "";
            facts.Add(Fact("They last until", $"{TimeText.At(order.OfferLapses, state.Now)} · {AdmiraltyList.Left(left)}", left < AdmiraltyList.TightHours / 3 ? Strained : null));
            facts.Add(Fact("Reward", Career.On(state) ? $"+{Admiralty.OrderPoints} promotion points{will}" : $"+{order.RewardRenown} renown · +{order.RewardPoints} points{will}", null));
            facts.Add(Fact("If not reached", "no penalty", null));
            if (offered)
            {
                facts.Add(Fact("Answer before", $"{TimeText.At(order.OfferLapses, state.Now)}: the clock is already running", null));
                facts.Add(Fact("If declined", "no cost", null));
            }
            else
                facts.Add(Fact("Progress", admiralty.ProgressOf(order), AdmiraltyList.Behind(order, state.Now) ? WarnText : null));
            facts.Add(Fact("Enemy last seen", _rescueEnemy, null));
        }
    }
}
