using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework D2: the end of the war is an Admiralty paper with five tiers) The war's papers under the new rules, told as the
    // Admiralty's are (OrderBriefing.Header, laid out by BriefingPaper, the staff's Voice), for the player's side:
    // - Offer: a peace offer standing (Sim/WarEnding: our terms to offer, the enemy's terms, an armistice): the situation (both meters,
    //   the day of the war), the proposal and what accepting it means, the staff's word; answered on its window (UI/Report/Peace.xaml:
    //   Fight on, or ACCEPT / OFFER TERMS);
    // - End: the war decided ("THE WAR IS OVER - MARGINAL VICTORY"): how it ended, the war will at the end (and what weariness took), the
    //   five biggest swings (not weariness nor the test menu's; the enemy's cause only as our side knew it: WarWillChange.CauseFor), the war in figures (battles, the
    //   losses as the campaign's log has them, the bases held), the staff's remark. The end panel's content under the new rules
    //   (UI/Ending/VictoryViewModel).
    internal static class WarPapers
    {
        public const int Swings = 5;

        // ---- An offer ----

        public static Briefing Offer(CampaignState state, PeaceOffer offer) => OrderBriefing.Invariant(() => BuildOffer(state, offer));

        public static string Subject(PeaceOffer offer) => offer.Kind switch
        {
            PeaceKind.OurTerms => "TALKS OPEN - TERMS MAY BE OFFERED",
            PeaceKind.TheirTerms => "THE ENEMY OFFERS TERMS",
            _ => "AN ARMISTICE IS PROPOSED",
        };

        // The window's coloured heading, and its accept button's words.
        public static string Heading(PeaceOffer offer) => offer.Kind == PeaceKind.OurTerms ? "TERMS MAY BE OFFERED" : offer.Kind == PeaceKind.TheirTerms ? "ENEMY TERMS" : "ARMISTICE";
        public static string AcceptText(PeaceOffer offer) => offer.Kind == PeaceKind.OurTerms ? "OFFER TERMS" : offer.Kind == PeaceKind.TheirTerms ? "ACCEPT TERMS" : "ACCEPT ARMISTICE";

        private static Briefing BuildOffer(CampaignState state, PeaceOffer offer)
        {
            string player = state.PlayerSideId, enemy = WarEnding.EnemyOf(state, player);
            WarWillDefinition rules = WarWill.Rules(state);
            var voice = new Voice("peace", offer.Id);
            string staff = Capital(Admiralty.StaffOf(state.Definition.Side(player)));
            Briefing b = OrderBriefing.Header(state, player, Subject(offer), offer.At);
            double ours = WarWill.Of(state, player), theirs = WarWill.Of(state, enemy);
            b.Add("SITUATION", new[]
            {
                $"Day {DayOfWar(state, offer.At)} of the war. War will: ours {WarWill.Shown(ours)}, the enemy's {WarWill.Shown(theirs)}.",
                $"Talks are open once a side's war will is at {WarWill.TalksAt(state):0} or below; the side ahead by {rules.termsLead:0} or more may end the war on its terms.",
            });
            b.Add("PROPOSAL", offer.Kind switch
            {
                PeaceKind.OurTerms => new[]
                {
                    "We lead by enough to end the war on our terms. Offered now, the enemy accepts them.",
                    "Offer terms: the war ends in a marginal victory. Fight on: the war goes on, and a decisive victory remains possible (the enemy's war will at 0, or the land war won).",
                },
                PeaceKind.TheirTerms => new[]
                {
                    "The enemy leads, and offers to end the war on its terms.",
                    "Accept: the war ends in a marginal defeat. Fight on: the war goes on; it may still turn, or end in a decisive defeat.",
                },
                _ => new[]
                {
                    "Neither side leads by enough to impose terms. An armistice is proposed through a neutral power.",
                    "Accept: the war ends in a draw. Fight on: the war goes on.",
                },
            });
            b.Add("REMARKS", new[]
            {
                $"The offer stands until answered, if the situation still allows it then. Turned down, another may come in {rules.offerEveryDays:0} days while the talks hold.",
                "Whatever the answer, the campaign may go on afterwards; the war will is then frozen and the result kept.",
            });
            b.Closing = offer.Kind == PeaceKind.TheirTerms ? voice.Pick("closing", $"{staff} awaits your answer.", "The decision is yours.")
                : voice.Pick("closing", "The decision is yours.", $"{staff} awaits your answer.");
            return b;
        }

        // ---- The end of the war ----

        public static Briefing End(CampaignState state) => OrderBriefing.Invariant(() => BuildEnd(state));

        public static string EndSubject(CampaignState state) => $"THE WAR IS OVER - {WarEnding.Name(WarEnding.TierOf(state, state.PlayerSideId)).ToUpperInvariant()}";

        private static Briefing BuildEnd(CampaignState state)
        {
            string player = state.PlayerSideId, enemy = WarEnding.EnemyOf(state, player);
            WarTier tier = WarEnding.TierOf(state, player);
            var voice = new Voice("war-end", state.VictoryAt.DayOfYear);
            string staff = Capital(Admiralty.StaffOf(state.Definition.Side(player)));
            Briefing b = OrderBriefing.Header(state, player, EndSubject(state), state.VictoryAt);
            int day = DayOfWar(state, state.VictoryAt);

            b.Add("HOW IT ENDED", new[]
            {
                $"{WarEnding.HowText(state, player)} {Ended(state)}",
                $"The war ended on {TimeText.Dated(state.VictoryAt)}, day {day} of the war.",
            });

            var will = new List<string> { $"Ours at the end: {WarWill.Shown(WarWill.Of(state, player))}. The enemy's: {WarWill.Shown(WarWill.Of(state, enemy))}." };
            double Weariness(string side) => -state.WarWill.Changes.Where(c => c.SideId == side && c.Kind == WarWillCause.Weariness).Sum(c => c.Amount);
            if (Weariness(player) > 0 || Weariness(enemy) > 0)
                will.Add($"War weariness took {WarWill.Shown(Weariness(player))} of ours and {WarWill.Shown(Weariness(enemy))} of the enemy's.");
            b.Add("WAR WILL", will);

            List<WarWillChange> swings = state.WarWill.Changes.Where(c => c.Kind != WarWillCause.Weariness && c.Kind != WarWillCause.Test && c.Amount != 0)
                .OrderByDescending(c => Math.Abs(c.Amount)).ThenBy(c => c.When).Take(Swings).ToList();
            b.Add("THE BIGGEST SWINGS", swings.Count == 0 ? new[] { "None worth naming: weariness alone wore the war down." }
                : swings.Select(c => $"{TimeText.Day(c.When)}: {(state.IsPlayerSide(c.SideId) ? "ours" : "the enemy's")} {WarWill.Signed(c.Amount)}, {c.CauseFor(player)}."));

            WarRecord war = state.War;
            CampaignLog log = state.Log ?? new CampaignLog();
            int Of(List<LogEntry> entries, params RecapKind[] kinds) => entries.Where(e => kinds.Contains(e.Kind)).Sum(e => e.Count);
            int held = state.Definition.bases.Count(x => state.OwnerOf(x.id) == player), theirs = state.Definition.bases.Count(x => state.OwnerOf(x.id) == enemy);
            b.Add("THE WAR IN FIGURES", new[]
            {
                $"{day} days of war; {war.Battles} battles ({war.Won} won, {war.Lost} lost) and {war.Strikes} air strikes on bases.",
                $"Our losses: {Of(log.Losses, RecapKind.Ship, RecapKind.Submarine)} ships and submarines, {Of(log.Losses, RecapKind.Aircraft)} aircraft.",
                $"The enemy's, as our reports had them: {Of(log.Kills, RecapKind.Ship, RecapKind.Submarine)} ships and submarines, {Of(log.Kills, RecapKind.Aircraft)} aircraft.",
                $"Bases held: {held} of ours, {theirs} of the enemy's, of {state.Definition.bases.Count}.",
            });

            b.Add("REMARKS", new[] { Remark(tier, staff, voice) });
            b.Closing = tier == WarTier.DecisiveVictory || tier == WarTier.MarginalVictory ? voice.Pick("closing", "Well done.", "The nation is in your debt.")
                : tier == WarTier.Draw ? "Carry on." : voice.Pick("closing", "Carry on.", "It is over.");
            return b;
        }

        // The end as the date line of the paper's first section words it, by how.
        private static string Ended(CampaignState state) => state.EndedBy switch
        {
            WarEndKind.Terms => "The talks ended the war on terms.",
            WarEndKind.Armistice => "The fighting stops where the lines stand.",
            WarEndKind.Collapse => "There was nothing left to negotiate.",
            WarEndKind.Overrun => "The war was decided on land.",
            _ => "The war was settled at sea and on the beaches.",
        };

        private static string Remark(WarTier tier, string staff, Voice voice) => tier switch
        {
            WarTier.DecisiveVictory => voice.Pick("remark", $"{staff} records a decisive victory: the enemy could not go on.", $"A complete victory. {staff} congratulates the fleet."),
            WarTier.MarginalVictory => voice.Pick("remark", $"{staff} records a victory: the terms are ours, though the enemy was not broken.",
                                                  $"The war is won at the table. {staff} notes that the enemy kept its fleet in being."),
            WarTier.Draw => voice.Pick("remark", $"{staff} records a draw: neither side could force the issue.", "An honourable peace, if not a victory."),
            WarTier.MarginalDefeat => voice.Pick("remark", $"{staff} records a defeat: the terms were the enemy's, though the fleet is still in being.",
                                                 "We have lost the war, not the fleet."),
            _ => voice.Pick("remark", $"{staff} records a decisive defeat: we could not go on.", "The war is lost."),
        };

        // The day of the war `at` falls in: 1 on the first.
        public static int DayOfWar(CampaignState state, DateTime at) => (int)Math.Floor(Math.Max(0, (at - state.Definition.start).TotalDays)) + 1;

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);
    }
}
