using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework D2) How a war ends under the new rules, from the war will
    // (Sim/WarWill), both sides:
    // - 100, pressure ((feedback F9) 50 before, still an older save's: WarWill.PressureAt): the first time a side's meter is
    //   at it or below, the player is told (ours: the staff; the enemy's: intelligence,
    //   the value alone), an alert that stops the clock (the plan's stop setting "a war-will threshold is crossed: always"). Package K's
    //   political cards hang on PressureReached.
    // - 25, talks: open once either meter is at 25 or below (told once). The side ahead by termsLead (10) or more may end the war on terms,
    //   a marginal victory for it: the player ahead may offer terms (TermsAvailable, OfferTerms; his staff's paper says so), which the
    //   enemy accepts; the enemy ahead offers its terms on a paper (Accept: a marginal defeat; Fight on). Within 10, an armistice is
    //   offered (Accept: a draw). An offer stands until answered; one whose situation has changed is withdrawn (Update), and an answer
    //   given later is weighed against the situation then (Accept); the enemy's terms and the armistice come again every offerEveryDays
    //   (3) while the talks hold; our own terms' paper once while they stand (the D3 button offers them after), again
    //   only once lost and back; an offer of another kind than the last switchHours (12) after it at the soonest.
    // - Pressure, the talks opening and every offer pause the game whatever "Pause on alerts" says (WarWillState.PauseNow); a standing
    //   offer holds the clock until answered (UI: CampaignUI.OutcomeHolds).
    // - 0, collapse: the other side's decisive victory, at once (Thresholds, from every change).
    // - taking every objective (Sim/Victory) is decisive too, under both rules. ((1.0.1 package 5: no conquest ending, since
    //   it is out of the player's hands) Under the classic rules only now; a save already ended by it reads as it was.)
    // - (Rework H3) so is a war overrun on land (WarEndKind.Overrun, Sim/Fronts/FrontOutcomes.EndsTheWar): the Central Front won
    //   whole by one side, or Japan completely invaded; no other front ends it (Korea, Taiwan, North Norway: a war will blow only).
    // The war's result (CampaignState.Victor, VictoryAt, EndedBy; TierOf: five tiers for a side) freezes the meters; the campaign may go
    // on as a sandbox. Its paper: Sim/WarPapers.End. Under the classic rules nothing here acts.
    internal static class WarEnding
    {
        // (Package K) A side's war will at pressure for the first time: its political cards may unlock. No content yet.
        public static Action<CampaignState, string> PressureReached;

        private static WarWillDefinition Rules(CampaignState state) => WarWill.Rules(state);

        // The player's enemy (the first other side).
        public static string EnemyOf(CampaignState state, string sideId) => state.Definition.sides.FirstOrDefault(s => s.id != sideId)?.id;

        // ---- The thresholds, at once ----

        // After every change (WarWill.Change, weariness): pressure reached, told once a side; a meter at 0, the war over.
        // Both at 0 in one update (`before`: the meters before it, weariness): the side lower before it collapses, a tie the first
        // in campaign.json's order.
        public static void Thresholds(CampaignState state, IReadOnlyDictionary<string, double> before = null)
        {
            if (!WarWill.On(state) || state.Decided)
                return;
            foreach (SideDefinition side in state.Definition.sides)
            {
                double will = WarWill.Of(state, side.id);
                if (will > WarWill.PressureAt(state) + 1e-9 || !state.WarWill.PressureReached.Add(side.id))
                    continue;
                string staff = Capital(Admiralty.StaffOf(state.Definition.Side(state.PlayerSideId)));
                state.Tell(state.PlayerSideId, state.IsPlayerSide(side.id)
                    ? $"{staff}: our war will is down to {WarWill.Shown(will)}. The government is under pressure at home; talks open if it falls to {WarWill.TalksAt(state):0}."
                    : $"Intelligence: the enemy's war will is down to {WarWill.Shown(will)}. Its government is under pressure at home; talks open if it falls to {WarWill.TalksAt(state):0}.",
                    MessageKind.Other, MessageLevel.Alert).Stops(FastForwardStop.WarWillThreshold);
                state.WarWill.PauseNow = true;
                PressureReached?.Invoke(state, side.id);
            }
            SideDefinition fallen = state.Definition.sides.Where(s => WarWill.Of(state, s.id) <= 1e-9)
                .OrderBy(s => before != null && before.TryGetValue(s.id, out double was) ? was : 0).FirstOrDefault();
            if (fallen != null)
                End(state, EnemyOf(state, fallen.id), WarEndKind.Collapse);
        }

        // ---- The talks, each step ----

        // The peace the situation offers now (null: no talks): the player's side ahead by termsLead or more, its terms; the enemy ahead, his;
        // else an armistice.
        public static PeaceKind? Standing(CampaignState state)
        {
            if (!WarWill.On(state) || state.Decided)
                return null;
            WarWillDefinition rules = Rules(state);
            string player = state.PlayerSideId, enemy = EnemyOf(state, player);
            double ours = WarWill.Of(state, player), theirs = WarWill.Of(state, enemy);
            if (Math.Min(ours, theirs) > WarWill.TalksAt(state) + 1e-9)
                return null;
            return ours - theirs >= rules.termsLead - 1e-9 ? PeaceKind.OurTerms : theirs - ours >= rules.termsLead - 1e-9 ? PeaceKind.TheirTerms : PeaceKind.Armistice;
        }

        // Our side may end the war on its terms now.
        public static bool TermsAvailable(CampaignState state) => Standing(state) == PeaceKind.OurTerms;

        // Each step (CampaignSim, after the weariness): the talks opened (told once); an offer standing whose situation has changed
        // withdrawn; a new one made when due.
        public static void Update(CampaignState state)
        {
            if (!WarWill.On(state) || state.Decided)
                return;
            Thresholds(state);
            PeaceKind? standing = Standing(state);
            WarWillState will = state.WarWill;
            if (standing != null && !will.TalksOpen)
            {
                will.TalksOpen = true;
                will.PauseNow = true;
                state.Tell(state.PlayerSideId, $"Talks open: a war will is at {WarWill.TalksAt(state):0} or below. Ours {WarWill.Shown(WarWill.Of(state, state.PlayerSideId))}, "
                                               + $"the enemy's {WarWill.Shown(WarWill.Of(state, EnemyOf(state, state.PlayerSideId)))}.", MessageKind.Other, MessageLevel.Alert)
                    .Stops(FastForwardStop.WarWillThreshold);
            }
            if (will.Offer != null && will.Offer.Kind != standing)
                Withdraw(state);
            // (Our terms lost: their paper may come again once they are back.)
            if (standing != PeaceKind.OurTerms)
                will.OurTermsPapered = false;
            if (standing is PeaceKind kind && will.Offer == null && Due(state, kind))
                Offer(state, kind);
        }

        // An offer of `kind` due now: our terms' paper once while they stand; the enemy's terms or an armistice as the last
        // offer's kind every offerEveryDays; a kind other than the last switchHours after it at the soonest (no withdraw and re-offer back
        // and forth while the lead hovers at termsLead).
        private static bool Due(CampaignState state, PeaceKind kind)
        {
            WarWillState will = state.WarWill;
            bool switched = will.LastOfferKind == null || state.Now >= will.LastOfferAt.AddHours(Rules(state).switchHours);
            if (kind == PeaceKind.OurTerms)
                return !will.OurTermsPapered && switched;
            return will.LastOfferKind == kind ? state.Now >= will.NextOfferAt : switched;
        }

        private static void Offer(CampaignState state, PeaceKind kind)
        {
            WarWillState will = state.WarWill;
            string player = state.PlayerSideId;
            will.Offer = new PeaceOffer { Id = ++will.OffersMade, Kind = kind, At = state.Now, SideId = kind == PeaceKind.OurTerms ? player : EnemyOf(state, player) };
            will.NextOfferAt = state.Now.AddDays(Rules(state).offerEveryDays);
            will.LastOfferKind = kind;
            will.LastOfferAt = state.Now;
            will.PauseNow = true;
            if (kind == PeaceKind.OurTerms)
                will.OurTermsPapered = true;
            string staff = Capital(Admiralty.StaffOf(state.Definition.Side(player)));
            state.Tell(player, kind switch
            {
                PeaceKind.OurTerms => $"{staff}: the enemy's war will is failing; we may offer terms and end the war (its paper waits for your answer).",
                PeaceKind.TheirTerms => "The enemy offers terms to end the war: its paper waits for your answer.",
                _ => "An armistice is proposed: its paper waits for your answer.",
            }, MessageKind.Other, MessageLevel.Alert).Stops(FastForwardStop.PeaceOffer);
        }

        // An offer whose situation has changed, withdrawn, told.
        private static void Withdraw(CampaignState state)
        {
            PeaceOffer offer = state.WarWill.Offer;
            state.WarWill.Offer = null;
            state.Tell(state.PlayerSideId, $"{What(offer.Kind)} no longer stands: the war will has moved since it was made.", MessageKind.Other, MessageLevel.Notice);
        }

        private static string What(PeaceKind kind) => kind switch
        {
            PeaceKind.OurTerms => "The chance to offer terms",
            PeaceKind.TheirTerms => "The enemy's offer of terms",
            _ => "The armistice proposed",
        };

        // ---- The player's answers ----

        // The standing offer accepted: the war ends as it says, if the situation still offers it (an answer given later is weighed against
        // the situation now: else the offer is withdrawn and why given). Null when accepted, else why not.
        public static string Accept(CampaignState state)
        {
            PeaceOffer offer = state.WarWill.Offer;
            if (!WarWill.On(state) || state.Decided || offer == null)
                return "No offer stands.";
            if (Standing(state) != offer.Kind)
            {
                state.WarWill.Offer = null;
                string why = $"{What(offer.Kind)} no longer stands: the war will has moved since it was made.";
                state.Tell(state.PlayerSideId, why, MessageKind.Other, MessageLevel.Notice);
                return why;
            }
            string player = state.PlayerSideId;
            if (offer.Kind == PeaceKind.Armistice)
                End(state, null, WarEndKind.Armistice);
            else
                End(state, offer.Kind == PeaceKind.OurTerms ? player : EnemyOf(state, player), WarEndKind.Terms);
            return null;
        }

        // The standing offer turned down: the war goes on; another may come in offerEveryDays.
        public static void FightOn(CampaignState state)
        {
            PeaceOffer offer = state.WarWill.Offer;
            if (offer == null)
                return;
            state.WarWill.Offer = null;
            state.Tell(state.PlayerSideId, offer.Kind == PeaceKind.OurTerms ? "We fight on: no terms offered." : $"We fight on: {What(offer.Kind).ToLowerInvariant()} turned down.",
                       MessageKind.Other, MessageLevel.Routine);
        }

        // ((Rework D3: "Offer terms" is a button) The top bar's and the Victory panel's Offer terms: our terms' paper put up
        // to confirm (its OFFER TERMS ends the war, Fight on cancels), as a standing offer of ours (the clock held until answered); no
        // message, and the offers' timing untouched (LastOfferAt, NextOfferAt). Null when up, else why not.
        public static string AskTerms(CampaignState state)
        {
            if (!TermsAvailable(state))
                return state.Decided ? "The war is over already." : $"No terms can be offered: talks need a war will at {WarWill.TalksAt(state):0} or below and a lead of {Rules(state).termsLead:0} or more.";
            WarWillState will = state.WarWill;
            // (Another offer standing (the enemy's, an armistice: the situation has moved past it, the next step would
            // withdraw it): withdrawn first, told.)
            if (will.Offer != null && will.Offer.Kind != PeaceKind.OurTerms)
                Withdraw(state);
            if (will.Offer?.Kind != PeaceKind.OurTerms)
                will.Offer = new PeaceOffer { Id = ++will.OffersMade, Kind = PeaceKind.OurTerms, At = state.Now, SideId = state.PlayerSideId };
            return null;
        }

        // Our side offers terms now (TermsAvailable; the staff's paper, or the test menu): the enemy accepts, the war is won on terms. Null
        // when done, else why not.
        public static string OfferTerms(CampaignState state)
        {
            if (!TermsAvailable(state))
                return state.Decided ? "The war is over already." : $"No terms can be offered: talks need a war will at {WarWill.TalksAt(state):0} or below and a lead of {Rules(state).termsLead:0} or more.";
            End(state, state.PlayerSideId, WarEndKind.Terms);
            return null;
        }

        // ---- The end ----

        // The war decided: `winner` (null: a draw), how; the offer gone, the meters frozen (CampaignState.Decided), the player told, the end
        // panel to come (CampaignUI.ShowVictory: VictoryShown false).
        public static void End(CampaignState state, string winner, WarEndKind how)
        {
            if (state.Decided)
                return;
            state.Victor = winner;
            state.VictoryAt = state.Now;
            state.EndedBy = how;
            state.WarWill.Offer = null;
            state.VictoryShown = false;
            WarTier tier = TierOf(state, state.PlayerSideId);
            state.Tell(state.PlayerSideId, $"The war is over: {Name(tier).ToLowerInvariant()}. {HowText(state, state.PlayerSideId)}", MessageKind.Other, MessageLevel.Alert);
        }

        // The war's result for `sideId`: decisive by conquest or collapse, marginal by terms, a draw by armistice; None while it goes on.
        public static WarTier TierOf(CampaignState state, string sideId)
        {
            if (!state.Decided)
                return WarTier.None;
            if (state.Victor == null)
                return WarTier.Draw;
            bool decisive = state.EndedBy == WarEndKind.Conquest || state.EndedBy == WarEndKind.Collapse || state.EndedBy == WarEndKind.Overrun;
            return state.Victor == sideId ? decisive ? WarTier.DecisiveVictory : WarTier.MarginalVictory
                : decisive ? WarTier.DecisiveDefeat : WarTier.MarginalDefeat;
        }

        public static string Name(WarTier tier) => tier switch
        {
            WarTier.DecisiveVictory => "Decisive victory",
            WarTier.MarginalVictory => "Marginal victory",
            WarTier.Draw => "Draw",
            WarTier.MarginalDefeat => "Marginal defeat",
            WarTier.DecisiveDefeat => "Decisive defeat",
            _ => "The war goes on",
        };

        // How it ended, for `sideId`: "The enemy accepted our terms." "Our war will collapsed."
        public static string HowText(CampaignState state, string sideId)
        {
            bool won = state.Victor == sideId;
            switch (state.EndedBy)
            {
                case WarEndKind.Collapse:
                    return won ? "The enemy's war will collapsed: it can fight no more." : "Our war will collapsed: we can fight no more.";
                case WarEndKind.Terms:
                    return won ? "The enemy accepted our terms." : "We accepted the enemy's terms.";
                case WarEndKind.Armistice:
                    return "An armistice was signed: neither side could force the issue.";
                // ((Rework H3) A land front that decides the war, FrontOutcomes.EndsTheWar: its words kept with the state.)
                case WarEndKind.Overrun:
                    return won ? $"The enemy was overrun on land: {state.OverrunWhat ?? "the decisive front is ours"}." : $"We were overrun on land: {state.OverrunWhat ?? "the decisive front is lost"}.";
                default:
                    return won ? "Every objective of ours was taken." : "The enemy took every objective of his.";
            }
        }

        // ---- The test menu (F7) ----

        // Both meters set (ours, then the enemy's), and an offer due at the next step whatever the last.
        public static void TestTalks(CampaignState state, double ours, double theirs)
        {
            if (!WarWill.On(state) || state.Decided)
                return;
            WarWill.TestSet(state, state.PlayerSideId, ours);
            WarWill.TestSet(state, EnemyOf(state, state.PlayerSideId), theirs);
            state.WarWill.NextOfferAt = state.Now;
            state.WarWill.LastOfferKind = null;
            state.WarWill.OurTermsPapered = false;
        }

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
