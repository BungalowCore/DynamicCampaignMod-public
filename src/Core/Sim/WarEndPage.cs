using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q4.4: the ending as a full end-of-war screen on the game's paper) What the end of the war
    // says, made once as it comes up (UI/Ending/VictoryViewModel), for the player's side, in every way a war ends:
    // - the front page: the newspaper's name (campaign.json's side "newspaper") and the date, a headline and a line under it by how the war ended,
    //   and the body. Under the new rules the end-of-war paper's text as it was (WarPapers.End), set as the front page: How it ended leads, War
    //   will and The biggest swings the left column, The war in figures and Remarks the right, its closing and who sent it at the foot. Under the
    //   classic rules the campaign's story ("endingWon", "endingLost") leads, the figures in two blocks, the objectives held where the new rules
    //   have the war will chart;
    // - the column beside it: the result, its line, and four figures: killed and lost from the campaign's log, as the paper beside them counts
    //   (every loss, in battle or not; the recap's in an older save with no log), weapons and the top unit from the recap (Sim/Recaps); the
    //   full lists in each tile's tip.
    // Every figure comes from what the campaign keeps; nothing here changes the state.
    internal sealed class WarEndPage
    {
        public const string NoNewspaper = "SPECIAL EDITION";
        public const string CouldNotLayOut = "(The page could not be laid out.)";

        public sealed class Block
        {
            public string Title;
            public List<string> Lines;
        }

        public sealed class Tile
        {
            public string Key, Value, Sub, Tip;
        }

        // ((Rework G6) "Your career" beside the honours, Career only: his name; the
        // facts beside his portrait (final and highest rank, last post, promoted, relieved, declined); the figures under them (his command's battles and
        // what it sank, what it lost, his points); one closing line in his superior's voice and who signs it.
        public sealed class CareerEnd
        {
            public string Name, Closing, Signed;
            public List<(string Label, string Value)> Facts = new List<(string, string)>(), Figures = new List<(string, string)>();
        }

        public string Masthead, Headline, Deck, Result, ResultLine, Tone, Closing, Signed, RecapBasis;
        public List<string> Lead = new List<string>();
        public List<Block> Left = new List<Block>(), Right = new List<Block>();
        public List<Tile> Tiles = new List<Tile>();
        // The classic rules' place of the war will chart: our objectives held, of those that count.
        public int ObjectivesHeld, ObjectivesNeeded;
        // (Null outside Career.)
        public CareerEnd YourCareer;

        public static WarEndPage Of(CampaignState state)
        {
            WarEndPage page = state.NewRules ? NewRules(state) : Classic(state);
            if (Career.On(state))
                page.YourCareer = CareerOf(state);
            return page;
        }

        // What is left when a page can't be made (the log has why): the result alone.
        public static WarEndPage Plain(CampaignState state)
        {
            WarTier tier = WarEnding.TierOf(state, state.PlayerSideId);
            string result = state.NewRules ? WarEnding.Name(tier).ToUpperInvariant() : state.Victor == state.PlayerSideId ? "VICTORY" : "DEFEAT";
            return new WarEndPage
            {
                Masthead = NoNewspaper, Headline = "THE WAR IS OVER", Deck = "", Result = result, ResultLine = "", Tone = ToneOf(state, tier),
                Lead = new List<string> { $"THE WAR IS OVER - {result}. {CouldNotLayOut}" },
            };
        }

        private static WarEndPage NewRules(CampaignState state)
        {
            string player = state.PlayerSideId, enemy = WarEnding.EnemyOf(state, player);
            WarTier tier = WarEnding.TierOf(state, player);
            int days = WarPapers.DayOfWar(state, state.VictoryAt);
            Briefing paper = WarPapers.End(state);
            var sections = paper.Sections;
            List<Block> Blocks(params int[] at) => at.Where(i => i < sections.Count).Select(i => new Block { Title = sections[i].Title, Lines = sections[i].Lines.Select(Minus).ToList() }).ToList();
            var page = new WarEndPage
            {
                Masthead = MastheadOf(state), Headline = HeadlineOf(state), Deck = DeckOf(state, days),
                Result = WarEnding.Name(tier).ToUpperInvariant(),
                ResultLine = $"{Days(days)} · war will {WarWill.Shown(WarWill.Of(state, player))} / {WarWill.Shown(WarWill.Of(state, enemy))}",
                Tone = ToneOf(state, tier), Closing = paper.Closing, Signed = paper.From,
                Lead = sections.Count > 0 ? sections[0].Lines.Select(Minus).ToList() : new List<string>(),
                Left = Blocks(1, 2), Right = Blocks(3, 4),
            };
            page.Figures(state);
            return page;
        }

        private static WarEndPage Classic(CampaignState state)
        {
            string player = state.PlayerSideId;
            bool won = state.Victor == player;
            int days = (int)Math.Max(0, (state.VictoryAt - state.Definition.start).TotalDays);
            var (held, needed) = Victory.Progress(state, player);
            WarRecord war = state.War;
            var page = new WarEndPage
            {
                Masthead = MastheadOf(state), Headline = won ? "VICTORY" : "DEFEAT", Deck = DeckOf(state, days),
                Result = won ? "VICTORY" : "DEFEAT", ResultLine = $"{Days(days)} · objectives {held} of {needed}", Tone = won ? "Good" : "Bad",
                Signed = state.Definition.Side(player)?.command?.ToUpperInvariant(),
                ObjectivesHeld = held, ObjectivesNeeded = needed,
                // ((0.25) The campaign's own words; the generic text where it has none.)
                Lead = new List<string>
                {
                    won ? state.Definition.Text("endingWon", "The last base the enemy held beyond its home soil has fallen. Its fleets are back behind their own coasts, and the sea is ours. The war is won.")
                        : state.Definition.Text("endingLost", "The enemy holds every base we had beyond our home soil. What is left of the fleet has fallen back to its last harbours. The war is lost."),
                },
                // ((0.22, N19) The war's running totals, not the last reports kept; air strikes on bases apart from battles.)
                Left = new List<Block>
                {
                    new Block
                    {
                        Title = "THE WAR", Lines = new List<string>
                        {
                            $"Ended {TimeText.Dated(state.VictoryAt)}, after {Days(days)} of war.",
                            $"Battles: {war.Battles} ({war.Won} won, {war.Lost} lost).",
                            $"Air strikes on bases: {war.Strikes} (ours and the enemy's).",
                        },
                    },
                },
                Right = new List<Block>
                {
                    new Block
                    {
                        Title = "THE RECKONING", Lines = new List<string>
                        {
                            $"Losses in battles and air strikes: {war.OurLosses} of ours, {war.TheirLosses} of theirs (ships and aircraft).",
                            $"Bases held: {held} of the {needed} that count.",
                        },
                    },
                },
            };
            // ((Rework G) No figure of a Career player's.)
            if (!Career.On(state))
                page.Right[0].Lines.Add($"Renown: {state.RenownOf(player)}.");
            page.Figures(state);
            return page;
        }

        // ---- Your career (Rework G6) ----

        private static CareerEnd CareerOf(CampaignState state)
        {
            CareerState career = state.CareerProgress;
            ServiceRecord service = state.Service;
            PlayerCharacter player = PlayerCommander.Of(state);
            NavyDefinition navy = PlayerCommander.NavyOf(state, player);
            int highest = Math.Max(career?.HighestRank ?? 0, PlayerCommander.RankIndex(state));
            string Times(string kind)
            {
                int n = service?.Events.Count(e => e.Kind == kind) ?? 0;
                return n == 0 ? "never" : n == 1 ? "once" : n == 2 ? "twice" : $"{n} times";
            }
            var end = new CareerEnd { Name = PlayerCommander.Title(state) };
            end.Facts.Add(("FINAL RANK", PlayerCommander.RankName(state)));
            end.Facts.Add(("HIGHEST", PlayerCommander.RankName(state.Definition, navy, state.PlayerSideId, highest, Commanders.Year(state))));
            end.Facts.Add(("LAST POST", LastPost(state)));
            end.Facts.Add(("PROMOTED", Times("promotion")));
            end.Facts.Add(("RELIEVED", Times("relief")));
            end.Facts.Add(("DECLINED", Times("declined")));
            end.Figures.Add(("COMMAND", $"{Count(service?.Battles ?? 0, "battle")} · {Count(service?.ShipsSunk ?? 0, "ship")}, {Number(service?.AircraftDowned ?? 0)} aircraft sunk or shot down"));
            end.Figures.Add(("LOST", $"{Count(service?.ShipsLost ?? 0, "ship")}, {Number(service?.AircraftLost ?? 0)} aircraft"));
            end.Figures.Add(("POINTS", $"{Number(Promotions.Points(state))} promotion points · {Number(career?.RequestPoints ?? 0)} in requests"));
            end.Closing = ClosingLine(state);
            end.Signed = (Career.OrderHeading(state)?.From ?? Career.SuperiorName(state))?.ToUpperInvariant();
            return end;
        }

        // His post as his record names it: "Sea of Japan sector", "TF 71.2"; his last one held when he has none now.
        private static string LastPost(CampaignState state)
        {
            CommandNode post = Career.PlayerNode(state);
            if (post == null)
                return state.Service?.Posts.LastOrDefault()?.Name ?? "None";
            return post.Level == CommandLevel.Sector ? $"{post.Commander} sector" : post.Level == CommandLevel.Theatre ? "The theatre" : post.Commander;
        }

        // The closing line: his superior's voice, by his temper (Admiralty.TemperTrait; a staff has none) and how the war went for his side.
        private static string ClosingLine(CampaignState state)
        {
            string trait = Admiralty.TemperTrait(Commanders.PersonOf(state, Career.SuperiorNode(state)));
            string temper = trait == "caustic" ? "sharp" : trait == "aggressive" || trait == "reckless" ? "bold" : trait == "cautious" || trait == "hesitant" ? "careful" : "plain";
            bool drawn = state.NewRules && WarEnding.TierOf(state, state.PlayerSideId) == WarTier.Draw, won = state.Victor == state.PlayerSideId && !drawn;
            var voice = new Voice("career end", Story.Hash($"{state.VictoryAt:yyyyMMddHH}"));
            return (temper, won, drawn) switch
            {
                ("sharp", true, _) => voice.Pick("close", "YOU COST ME SHIPS AND WON ME A WAR. ON BALANCE, ADEQUATE.", "IT WENT BETTER THAN YOUR REPORTS DID. ON BALANCE, ADEQUATE."),
                ("sharp", _, true) => voice.Pick("close", "NEITHER WON NOR LOST, WHICH IS ABOUT WHAT I EXPECTED OF YOU.", "YOU KEPT US LEVEL. DO NOT MISTAKE THAT FOR A VICTORY."),
                ("sharp", _, _) => voice.Pick("close", "WE LOST. YOUR PART IN THAT IS IN MY REPORT.", "THE WAR IS LOST AND YOU WERE THERE. MAKE OF THAT WHAT YOU WILL."),
                ("bold", true, _) => voice.Pick("close", "YOU WENT AT THEM AND KEPT GOING. I WOULD HAVE YOU AGAIN.", "GOOD HUNTING, ALL OF IT. THE NAVY NEEDS MORE LIKE YOU."),
                ("bold", _, true) => voice.Pick("close", "WE SHOULD HAVE PUSHED HARDER, AND YOU WOULD HAVE GONE. THAT COUNTS.", "NO ONE WON THIS ONE. YOU FOUGHT AS IF WE COULD."),
                ("bold", _, _) => voice.Pick("close", "WE LOST, BUT NOT FOR WANT OF FIGHT ON YOUR PART.", "BEATEN, NOT SHAMED. HOLD YOUR HEAD UP."),
                ("careful", true, _) => voice.Pick("close", "YOU BROUGHT MORE HOME THAN I DARED EXPECT. THE NAVY THANKS YOU, AND SO DO I.", "A WAR WON AND MOST OF YOUR PEOPLE BROUGHT BACK. WELL DONE."),
                ("careful", _, true) => voice.Pick("close", "WE ARE STILL AFLOAT, AND YOU HAD A HAND IN THAT. IT IS NOT NOTHING.", "A HARD PEACE, BUT A PEACE. THANK YOU FOR YOUR CARE."),
                ("careful", _, _) => voice.Pick("close", "WE DID WHAT WE COULD WITH WHAT WE HAD. YOU LOOKED AFTER YOUR PEOPLE.", "IT WAS NOT ENOUGH, AND IT WAS NOT YOUR FAULT ALONE."),
                (_, true, _) => voice.Pick("close", "YOUR SERVICE IN THIS WAR IS NOTED WITH APPROVAL.", "WELL DONE. THE COUNTRY OWES YOU A GOOD DEAL."),
                (_, _, true) => voice.Pick("close", "YOUR SERVICE IN THIS WAR IS NOTED.", "AN HONEST PEACE, AND YOU HELPED TO EARN IT."),
                _ => voice.Pick("close", "YOUR SERVICE IN THIS WAR IS NOTED, WITH REGRET FOR HOW IT ENDED.", "THE WAR IS LOST. YOU DID YOUR DUTY."),
            };
        }

        public const string AsReported = "ships by class, the rest as our reports had them";

        // The four figures. (Ships count the submarines, as the paper's "ships and submarines" and the Victory window's Losses tab.)
        private void Figures(CampaignState state)
        {
            CampaignRecap recap = state.Recap ?? new CampaignRecap();
            Recaps.Lines lines = Recaps.Text(state);
            (string Name, int Kills)? top = Recaps.TopUnit(state);
            CampaignLog log = state.Log;
            Tile Tally(string key, string title, List<LogEntry> entries, Func<RecapKind, int> kept, string keptLines)
            {
                bool logged = entries != null && entries.Count > 0;
                int Of(RecapKind kind) => logged ? entries.Where(e => e.Kind == kind).Sum(e => e.Count) : kept(kind);
                int all = Of(RecapKind.Ship) + Of(RecapKind.Submarine) + Of(RecapKind.Aircraft) + Of(RecapKind.Land);
                string aircraft = $"{Number(Of(RecapKind.Aircraft))} aircraft";
                return new Tile
                {
                    Key = key, Value = Count(Of(RecapKind.Ship) + Of(RecapKind.Submarine), "ship"), Sub = Of(RecapKind.Land) > 0 ? $"{aircraft} · {Number(Of(RecapKind.Land))} ashore" : aircraft,
                    Tip = $"{title}: {Number(all)}\n{(logged ? Recaps.ByKind(entries) : keptLines)}",
                };
            }
            Tiles = new List<Tile>
            {
                Tally("KILLED", $"Enemy destroyed, {AsReported}", log?.Kills, recap.KillsOf, lines.Killed),
                Tally("LOST", "Our losses", log?.Losses, recap.LossesOf, lines.Lost),
                new Tile { Key = "WEAPONS", Value = Number(recap.Weapons.Values.Sum()), Sub = "fired", Tip = $"{lines.WeaponsTitle}\n{lines.Weapons}" },
                new Tile
                {
                    Key = "TOP UNIT", Value = top?.Name ?? "None", Sub = top == null ? "no kills credited" : Count(top.Value.Kills, "kill"),
                    Tip = $"{lines.TopTitle}\n{lines.Top}",
                },
            };
            RecapBasis = lines.Note;
        }

        private static string MastheadOf(CampaignState state)
        {
            string name = state.Definition.Side(state.PlayerSideId)?.newspaper;
            string date = state.VictoryAt.ToString("d MMMM yyyy", CultureInfo.InvariantCulture).ToUpperInvariant();
            return $"{(string.IsNullOrWhiteSpace(name) ? NoNewspaper : name.ToUpperInvariant())} · {date}";
        }

        // The headline: short (it stands large on the paper), by how the war ended.
        private static string HeadlineOf(CampaignState state)
        {
            bool won = state.Victor == state.PlayerSideId;
            switch (state.EndedBy)
            {
                case WarEndKind.Armistice: return "ARMISTICE";
                case WarEndKind.Terms: return won ? "THE ENEMY YIELDS" : "TERMS ACCEPTED";
                case WarEndKind.Collapse: return won ? "THE ENEMY BREAKS" : "WAR LOST";
                case WarEndKind.Overrun: return won ? "VICTORY ON LAND" : "OVERRUN";
                default: return won ? "VICTORY" : "DEFEAT";
            }
        }

        private static string DeckOf(CampaignState state, int days)
        {
            bool won = state.Victor == state.PlayerSideId;
            string after = $"after {Days(days)} of war";
            switch (state.EndedBy)
            {
                case WarEndKind.Armistice: return $"Neither side could force the issue {after}";
                case WarEndKind.Terms: return won ? $"The enemy accepts our terms {after}" : $"We accept the enemy's terms {after}";
                case WarEndKind.Collapse: return won ? $"The enemy can fight no more {after}" : $"We can fight no more {after}";
                case WarEndKind.Overrun: return won ? $"The enemy is overrun on land {after}" : $"We are overrun on land {after}";
                default: return won ? $"Every objective taken {after}" : $"The enemy takes every objective {after}";
            }
        }

        private static string ToneOf(CampaignState state, WarTier tier) =>
            !state.NewRules ? state.Victor == state.PlayerSideId ? "Good" : "Bad"
            : tier == WarTier.DecisiveVictory || tier == WarTier.MarginalVictory ? "Good" : tier == WarTier.Draw ? "Warn" : "Bad";

        // A paper's figure as the Q rules print a minus ("the enemy's -15": U+2212).
        public static string Minus(string line) => Regex.Replace(line, @"(?<![\w-])-(?=\d)", "\u2212");

        private static string Days(int days) => $"{days} day{(days == 1 ? "" : "s")}";

        private static string Number(int n) => n.ToString("#,0", CultureInfo.InvariantCulture);

        private static string Count(int n, string what) => $"{Number(n)} {what}{(n == 1 ? "" : "s")}";
    }
}
