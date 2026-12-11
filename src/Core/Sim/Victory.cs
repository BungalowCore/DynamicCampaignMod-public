using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // How the campaign is won (0.21: victory conditions; blue: everything captured outside
    // mainland Russia and China, islands included; red: the mirror, every base outside mainland Australia): a side wins once it holds
    // every base of the theatre but those on the enemy's home soil (campaign.json "homeland": mainland Russia and China
    // for red, mainland Australia for blue). Its own home soil counts: it must still hold it. Checked as the campaign runs
    // (Check, CampaignSim.Advance); the first side to get there has won (CampaignState.Victor), told to the player as a
    // victory or a defeat; the campaign may go on after it.
    // 0.22 (Hawaii exempt): a base may be no objective for a side though not the enemy's home soil (campaign.json
    // "notObjectiveFor": Pearl Harbor and Hickam for red, which could never reach them), so that red can win too.
    internal static class Victory
    {
        // The bases `sideId` must hold to win: every one but the enemy's homeland and those exempt for it.
        public static List<BaseDefinition> Objectives(CampaignState state, string sideId) =>
            state.Definition.bases.Where(b => !(b.homeland && b.side != sideId) && !b.IsObjectiveExemptFor(sideId)).ToList();

        // How many of them it holds, of how many.
        public static (int Held, int Needed) Progress(CampaignState state, string sideId)
        {
            List<BaseDefinition> objectives = Objectives(state, sideId);
            return (objectives.Count(b => state.OwnerOf(b.id) == sideId), objectives.Count);
        }

        // The bases it still has to take (by name).
        public static List<BaseDefinition> ToTake(CampaignState state, string sideId) =>
            Objectives(state, sideId).Where(b => state.OwnerOf(b.id) != sideId).OrderBy(b => b.name).ToList();

        public static bool Achieved(CampaignState state, string sideId)
        {
            var (held, needed) = Progress(state, sideId);
            return needed > 0 && held == needed;
        }

        // The campaign won by a side, once (null while it goes on); told to the player.
        // ((Rework D2) Under the new rules too, a decisive victory (WarEnding.TierOf: EndedBy Conquest); not once the war is decided another
        // way, an armistice among them, which has no Victor.)
        // ((1.0.1 package 5: no conquest ending, since it is out of the player's hands) None under the new rules (every
        // game begun since they came): the game master taking an AI-run side's bases abroad ended Red Storm Rising on day 13 in the 30-day runs.
        // Wars end by war will, talks or the land war; the objectives stay what the AI goes for. A classic-rules save, whose only ending this is,
        // keeps it; a save already ended by conquest loads as it was (WarEnding.TierOf).)
        public static void Check(CampaignState state)
        {
            if (state.Decided || state.NewRules)
                return;
            SideDefinition winner = state.Definition.sides.FirstOrDefault(s => Achieved(state, s.id));
            if (winner == null)
                return;
            state.Victor = winner.id;
            state.VictoryAt = state.Now;
            state.EndedBy = WarEndKind.Conquest;
            // (As WarEnding.End: an offer standing goes, the war decided; nothing answers it any more.)
            state.WarWill.Offer = null;
            bool ours = state.IsPlayerSide(winner.id);
            SideDefinition enemy = state.Definition.sides.FirstOrDefault(s => s.id != winner.id);
            // (The bases it didn't need besides the enemy's home soil: "and Pearl Harbor, Hickam AFB".)
            List<string> spared = state.Definition.bases.Where(b => b.IsObjectiveExemptFor(winner.id)).Select(b => b.name).ToList();
            string besides = spared.Count == 0 ? "" : $" and {string.Join(", ", spared)}";
            // (0.25: the campaign's own words, "messageVictory" and "messageDefeat", with {enemy}, {winner} and {besides} filled in.)
            state.Tell(state.PlayerSideId,
                ours ? state.Definition.Text("messageVictory", "Victory. Every base outside {enemy}'s home soil{besides} is ours: the campaign is won.",
                           ("enemy", enemy?.name ?? "the enemy"), ("besides", besides))
                     : state.Definition.Text("messageDefeat", "Defeat. {winner} holds every base outside our home soil{besides}: the campaign is lost.",
                           ("winner", winner.name), ("besides", besides)),
                MessageKind.Other, MessageLevel.Alert);
        }
    }
}
