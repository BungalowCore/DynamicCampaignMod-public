using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework M1g-2: the relief and promotion papers as the game's naval message, the new post readable) HQ's career paper (a promotion's
    // offer of posts, a relief of command, new orders: Promotions) worded as the game's message traffic (NavalMessage): from the side's fleet
    // headquarters to the player, his side's command for information, the subject; numbered paragraphs before the post (or the posts on offer)
    // and after it; the sender's line and the message's number. Pure: the UI lays it out (UI/Honours/CareerPaper.xaml) with the post in a ruled
    // frame in black ink.
    internal sealed class CareerMessage
    {
        public string Department, Precedence, Classification, PrecedenceLine, Routing;
        public string From, To, Info, Subject;
        // The paragraphs before the posts (the last one leads to them), and after them.
        public readonly List<string> Before = new List<string>();
        public readonly List<string> After = new List<string>();
        // The posts as the frame prints them: lettered "A.", "B." when there is a choice.
        public readonly List<CareerMessagePost> Posts = new List<CareerMessagePost>();
        public string Sender, Number;
    }

    internal sealed class CareerMessagePost
    {
        public string Letter, Name, Line;
        public bool Recommended;
    }

    internal static class CareerOrders
    {
        public const string RecommendedNote = "RECOMMENDED: IT HOLDS YOUR FLAGSHIP'S GROUP";

        public static CareerMessage Of(CampaignState state, CareerPaper paper)
        {
            SideDefinition side = state.Definition?.Side(state.PlayerSideId);
            PlayerCharacter player = PlayerCommander.Of(state);
            NavyDefinition navy = PlayerCommander.NavyOf(state, player);
            string rank = Promotions.RankName(state, paper.Rank), from = Promotions.RankName(state, paper.FromRank);
            string shortRank = PlayerCommander.RankName(state.Definition, navy, state.PlayerSideId, paper.Rank, Commanders.Year(state), shortForm: true);
            bool promotion = paper.Kind == CareerPaperKind.Promotion, reassigned = paper.Kind == CareerPaperKind.Reassigned;
            var m = new CareerMessage
            {
                Department = NavalMessage.Department(navy?.id, navy?.name),
                Precedence = paper.Kind == CareerPaperKind.Relief ? NavalMessage.Immediate : NavalMessage.Priority,
                Classification = NavalMessage.Confidential,
                From = !string.IsNullOrWhiteSpace(side?.hq) ? side.hq.ToUpperInvariant() : "HEADQUARTERS",
                To = $"{(shortRank ?? rank).Replace(".", "")} {player?.Name ?? PlayerCommander.Unnamed}".ToUpperInvariant(),
                Info = !string.IsNullOrWhiteSpace(side?.command) ? side.command.ToUpperInvariant() : "FILE",
                Subject = promotion ? "PROMOTION AND COMMAND" : reassigned ? "NEW ORDERS" : "RELIEF OF COMMAND",
            };
            string key = $"career/{paper.Id}/{paper.Kind}";
            m.PrecedenceLine = NavalMessage.PrecedenceLine(m.Precedence, ContactBriefing.Dtg(paper.At));
            m.Routing = NavalMessage.Routing(m.From, key, paper.At);
            m.Number = $"#{NavalMessage.Serial(key)}";
            // (Signed by his navy's office where the awards book names one: "CINCPACFLT · SECRETARY OF THE NAVY".)
            string signatory = Awards.Book(state)?.NavyOrGeneric(navy?.id)?.signatory;
            m.Sender = !string.IsNullOrWhiteSpace(signatory) ? $"{m.From} · {signatory.ToUpperInvariant()}" : $"{m.From} SENDS";

            const string c = NavalMessage.Confidential, u = NavalMessage.Unclassified;
            string noneFree = "No command is free at present: you wait at HQ, and are given the first one that is.";
            int n = 0;
            string P(string classification, string text) => NavalMessage.Paragraph(++n, classification, text);
            if (promotion)
            {
                m.Before.Add(P(u, $"For your services in command you are promoted to the rank of {rank}, from {from}, effective this date."));
                m.Before.Add(P(c, paper.Offers.Count > 1 ? $"HQ offers you {paper.Offers.Count} commands at that rank. Choose one:"
                    : paper.Offers.Count == 1 ? "HQ gives you this command:" : noneFree));
                // ((M1b) The former task force only when he has one (not an air base's commander).)
                m.After.Add(P(u, (Promotions.Own(state) is TaskForce own ? $"{own.Name} stays with you as your flagship's group. " : "")
                                 + "What you leave goes to the commanders HQ appoints."));
            }
            else if (reassigned)
            {
                m.Before.Add(P(c, paper.Why));
                m.Before.Add(P(u, "This is no reflection on your command: you keep your rank and your promotion points."));
                m.Before.Add(P(c, paper.Offers.Count > 0 ? "New post. Report forthwith to:" : noneFree));
                m.After.Add(P(u, "Your decorations and your record stand."));
            }
            else
            {
                m.Before.Add(P(c, paper.Why));
                m.Before.Add(P(c, (paper.Rank < paper.FromRank ? $"You are relieved of command and reduced to {rank}. " : "You are relieved of command. ")
                                  + $"Your decorations stand. Your promotion points are set {Promotions.ReliefCost} below your rank's (shown as 0 at the lowest rank, where the points you earn next pay it off first): the next promotion is earned again."));
                m.Before.Add(P(c, paper.Offers.Count > 0 ? "New post. Report forthwith to:" : noneFree));
                m.After.Add(P(u, "What you leave goes to the commanders HQ appoints."));
            }
            bool choice = promotion && paper.Offers.Count > 1;
            for (int i = 0; i < paper.Offers.Count; i++)
                m.Posts.Add(new CareerMessagePost
                {
                    Letter = choice ? $"{(char)('A' + i)}." : "",
                    Name = (paper.Offers[i].Name ?? "").ToUpperInvariant(),
                    Line = (paper.Offers[i].Line ?? "").ToUpperInvariant(),
                    Recommended = choice && i == paper.Default,
                });
            return m;
        }
    }
}
