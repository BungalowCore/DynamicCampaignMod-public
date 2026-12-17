using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework F4b) What the panels show of the player's named commanders, worked out
    // here (pure, tested) so the view models only bind it: the commander block of the MISSION panel and of the base's Command tab (Card: the
    // portrait from mod/portraits/manifest.json when one fits, else an empty dark frame, NO PHOTO, with the
    // rank's short form; the rank, name, traits with what each does, the grade and an experience bar; Relieve; a vacant post's three candidates
    // and the countdown to the first's taking over; the Veteran's assigned trait to pick), and the Admiralty Command tab's roster (Roster: name,
    // rank, post, grade, traits, record; the reserve pool; the posts waiting for a pick).
    internal static class CommanderView
    {
        // One trait as shown: its name, kind and what it does (its tooltip); an assignable one's id (its Pick).
        internal sealed class TraitLine
        {
            public string Id, Name, Kind, Tip;
        }

        // One of a vacant post's candidates: who, their grade, their traits, and where they come from.
        internal sealed class CandidateLine
        {
            public int PersonId;
            public string Title, Grade, Traits, Tip;
        }

        // The commander block of a node.
        internal sealed class Card
        {
            public bool Vacant;
            public int PersonId;
            public string Title, Name, Rank, RankShort, Colour, Navy, PortraitFile, Grade, XpText, Record, Since;
            // Its experience towards the next grade (0..1; 1 for a Veteran).
            public double XpShare;
            public readonly List<TraitLine> Traits = new List<TraitLine>();
            public bool CanRelieve;
            public string RelieveTip;
            // A vacant post's choice: why, the countdown, the candidates.
            public string VacantText, Countdown;
            public readonly List<CandidateLine> Candidates = new List<CandidateLine>();
            // The Veteran's pick (the assigned trait is picked at Veteran, once; only under the player).
            public bool AssignOpen;
            public string AssignText;
            public readonly List<TraitLine> Assignable = new List<TraitLine>();
        }

        // One line of the roster: a commander at a post, in the reserve or lost.
        internal sealed class RosterLine
        {
            public int PersonId, NodeId;
            public string Title, Rank, Post, Grade, Traits, TraitsTip, Record, Status;
            public bool CanRelieve;
            // ((Rework F5: the roster sorted and filtered by grade, post, navy, status) What it is sorted and filtered by: their
            // name (family name), navy (id and name), points, where they are, and their place in the tree's order (Roster's).
            public string Name, Navy, NavyName;
            public double Xp;
            public CommanderStatus Kind;
            public int Order;
            // ((Rework Q1.8) Their rank on the ladder (AdmiraltyList.RankIndex), for the RANK sort.)
            public int RankIndex;
        }

        // ((Rework F5) How the Commanders tab sorts its roster.)
        internal enum RosterSort
        {
            Post,
            Name,
            Grade,
            Navy,
            Status,
            // ((Rework Q1.8) The roster's RANK head: the highest first.)
            Rank,
        }

        // ((Rework F5) The Commanders tab's filters (null: any) and sort.)
        internal sealed class RosterFilter
        {
            public string Grade, Navy;
            public CommanderStatus? Status;
            public RosterSort Sort = RosterSort.Post;
            public bool Descending;
        }

        // ((Rework F5) One post of a commander's career as shown: "Captain · DESRON 15", "4 May 06:00 – 6 May 14:00", "relieved".)
        internal sealed class CareerLine
        {
            public string Post, Dates, Ended;
            public bool Now;
        }

        public static readonly string[] Grades = { "Green", "Seasoned", "Veteran" };

        // ((Rework F5) The roster filtered and sorted: by post (the tree's order: those at posts by level, then the reserve, then the
        // lost), name, grade (most points first), navy (then post) or status (at a post, reserve, lost; then post). Descending turns it round.
        // Ties keep the tree's order.)
        public static List<RosterLine> Query(IEnumerable<RosterLine> lines, RosterFilter filter)
        {
            filter ??= new RosterFilter();
            IEnumerable<RosterLine> kept = lines.Where(l => (filter.Grade == null || l.Grade == filter.Grade) && (filter.Navy == null || l.Navy == filter.Navy)
                                                            && (filter.Status == null || l.Kind == filter.Status));
            IOrderedEnumerable<RosterLine> sorted = filter.Sort switch
            {
                RosterSort.Name => kept.OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase),
                RosterSort.Grade => kept.OrderByDescending(l => l.Xp),
                RosterSort.Navy => kept.OrderBy(l => l.NavyName, StringComparer.OrdinalIgnoreCase),
                RosterSort.Status => kept.OrderBy(l => l.Kind),
                RosterSort.Rank => kept.OrderByDescending(l => l.RankIndex),
                _ => kept.OrderBy(l => l.Order),
            };
            List<RosterLine> list = sorted.ThenBy(l => l.Order).ToList();
            if (filter.Descending)
                list.Reverse();
            return list;
        }

        // ((Rework F5: the card with the career, posts held and battles) The posts a commander has held, the latest first.
        public static List<CareerLine> Career(CampaignState state, CommanderPerson person)
        {
            var lines = new List<CareerLine>();
            if (person == null)
                return lines;
            NavyDefinition navy = Commanders.NavyOf(state, person);
            int year = Commanders.Year(state);
            foreach (CommanderPost post in Enumerable.Reverse(person.Career))
                lines.Add(new CareerLine
                {
                    Post = $"{navy.Rank(post.RankKey ?? CommanderBook.Captain, year)} · {post.Post ?? "a command"}",
                    Dates = post.Open ? $"since {TimeText.At(post.From)}" : $"{TimeText.At(post.From)} – {TimeText.At(post.To)}",
                    Ended = post.Open ? "held now" : post.Ended ?? "",
                    Now = post.Open,
                });
            return lines;
        }

        public static TraitLine Line(CommanderBook book, string id)
        {
            TraitDefinition trait = book.Trait(id);
            string kind = trait?.kind switch
            {
                CommanderBook.Flaw => "Flaw",
                CommanderBook.Earned => "Earned",
                CommanderBook.Assignable => "Assigned",
                _ => "Personality",
            };
            return new TraitLine { Id = id, Name = trait?.name ?? id, Kind = kind, Tip = trait?.text ?? "" };
        }

        public static string TraitsText(CommanderBook book, CommanderPerson person) =>
            person.Traits.Any() ? string.Join(", ", person.Traits.Select(t => book.Trait(t)?.name ?? t)) : "no traits";

        public static string TraitsTip(CommanderBook book, CommanderPerson person) =>
            string.Join("\n", person.Traits.Select(t => Line(book, t))
                .Select(line => string.IsNullOrEmpty(line.Tip) ? line.Name : $"{line.Name}: {line.Tip}"));

        // "7 / 12 points: Seasoned, 5 to Veteran".
        public static (string Text, double Share) Experience(double xp)
        {
            string points = xp.ToString("0.#", CultureInfo.InvariantCulture);
            if (xp >= Commanders.VeteranAt)
                return ($"{points} points: Veteran", 1);
            double from = xp >= Commanders.SeasonedAt ? Commanders.SeasonedAt : 0, to = xp >= Commanders.SeasonedAt ? Commanders.VeteranAt : Commanders.SeasonedAt;
            string next = xp >= Commanders.SeasonedAt ? "Veteran" : "Seasoned";
            return ($"{points} points: {Commanders.Grade(xp)}, {(to - xp).ToString("0.#", CultureInfo.InvariantCulture)} to {next}", Math.Max(0, Math.Min(1, (xp - from) / (to - from))));
        }

        // "3 battles (2 won, 1 lost) · 12,400 t sunk · 1 ship lost".
        public static string Record(CommanderPerson p)
        {
            var parts = new List<string>
            {
                p.Battles == 0 ? "no battles yet" : $"{p.Battles} battle{(p.Battles == 1 ? "" : "s")} ({p.Won} won, {p.Lost} lost)",
            };
            if (p.TonnageSunk >= 1)
                parts.Add($"{p.TonnageSunk.ToString("#,0", CultureInfo.InvariantCulture)} t sunk");
            if (p.ShipsLost > 0)
                parts.Add($"{p.ShipsLost} ship{(p.ShipsLost == 1 ? "" : "s")} lost" + (p.CapitalsLost > 0 ? $" ({p.CapitalsLost} capital)" : ""));
            return string.Join(" · ", parts);
        }

        // A node's commander block (null for the Theatre, the player's own).
        public static Card CardOf(CampaignState state, CommandNode node)
        {
            if (node == null || node.Level == CommandLevel.Theatre || state.Command == null)
                return null;
            CommanderBook book = Commanders.Book(state);
            CommanderStaff staff = Commanders.StaffOf(state);
            var card = new Card();
            CommanderPerson person = Commanders.PersonOf(state, node);
            if (person == null)
            {
                card.Vacant = true;
                card.Title = card.Name = "No commander";
                NavyDefinition navy = Commanders.NavyFor(state, node);
                card.Colour = navy.colour;
                card.Navy = navy.name;
                card.RankShort = "";
                Replacement open = staff.ReplacementFor(node.Id);
                card.VacantText = open == null ? "Its new commander is being appointed." : $"Its post is vacant ({open.Why}): pick its new commander.";
                if (open != null)
                {
                    double left = Math.Max(0, Commanders.ReplaceHours * 60 - (state.Now - open.Opened).TotalMinutes);
                    CommanderPerson first = staff.Person(open.Candidates.FirstOrDefault());
                    card.Countdown = first == null ? null : $"{Commanders.Title(state, first)} takes over in {Math.Ceiling(left):0} min unless you pick.";
                    foreach (int id in open.Candidates)
                        if (staff.Person(id) is CommanderPerson c)
                            card.Candidates.Add(new CandidateLine
                            {
                                PersonId = c.Id, Title = Commanders.Title(state, c), Grade = Commanders.Grade(c.Xp), Traits = TraitsText(book, c),
                                Tip = (c.Status == CommanderStatus.Reserve ? $"From the reserve pool. {Record(c)}.\n" : "") + TraitsTip(book, c),
                            });
                }
                return card;
            }
            return Fill(state, card, person, node);
        }

        // ((Rework F5: a click opens the card) A commander's card by person: at a post their node's (Relieve, the trait to assign);
        // in the reserve or lost, the same card without them ("In the reserve pool since ...", "Lost with ...").
        public static Card CardOfPerson(CampaignState state, CommanderPerson person)
        {
            if (person == null || state.Command == null)
                return null;
            if (person.Status == CommanderStatus.Active && Commanders.NodeOf(state, person) is CommandNode node)
                return CardOf(state, node);
            Card card = Fill(state, new Card(), person, null);
            CommanderPost last = person.Career.LastOrDefault();
            card.Since = person.Status == CommanderStatus.Lost ? $"Lost{(last?.Ended is string how && how.StartsWith("lost") ? how.Substring(4) : "")}{(last != null && !last.Open ? $" on {TimeText.Day(last.To)}" : "")}"
                : person.Status == CommanderStatus.Reserve ? $"In the reserve pool{(last != null && !last.Open ? $" since {TimeText.At(last.To)}" : "")}" : "A candidate";
            return card;
        }

        // A commander's own part of a card; `node` their post (null: none; no Relieve, no trait to assign).
        private static Card Fill(CampaignState state, Card card, CommanderPerson person, CommandNode node)
        {
            CommanderBook book = Commanders.Book(state);
            NavyDefinition own = Commanders.NavyOf(state, person);
            card.PersonId = person.Id;
            card.Title = Commanders.Title(state, person);
            card.Name = person.Name;
            card.Rank = Commanders.RankName(state, person);
            card.RankShort = Commanders.RankName(state, person, true);
            card.Colour = own.colour;
            card.Navy = own.name;
            card.PortraitFile = PortraitOf(state, person);
            card.Grade = Commanders.Grade(person.Xp);
            (card.XpText, card.XpShare) = Experience(person.Xp);
            card.Record = Record(person);
            card.Since = $"In command since {TimeText.At(person.Since)}";
            card.Traits.AddRange(person.Traits.Select(t => Line(book, t)));
            card.CanRelieve = node != null;
            card.RelieveTip = node == null ? null
                : $"Relieve {card.Title} of {node.Commander}: to the reserve pool; you pick the new commander among three (the first takes over after {Commanders.ReplaceHours:0} h).";
            card.AssignOpen = node != null && person.Assigned == null && person.Xp >= Commanders.VeteranAt && Commanders.UnderPlayer(state, person);
            if (card.AssignOpen)
            {
                card.Assignable.AddRange(Commanders.Assignable(state, person).Select(t => Line(book, t.id)));
                card.AssignOpen = card.Assignable.Count > 0;
                card.AssignText = "A Veteran: pick one trait to assign (once; it can't be changed).";
            }
            return card;
        }

        // The roster: those at posts (in the tree's order), then the reserve pool (most experienced first), then the lost.
        public static List<RosterLine> Roster(CampaignState state)
        {
            var lines = new List<RosterLine>();
            CommandTree tree = state.Command;
            CommanderStaff staff = Commanders.StaffOf(state);
            if (tree == null || staff == null)
                return lines;
            CommanderBook book = Commanders.Book(state);
            RosterLine Of(CommanderPerson p, CommandNode node, string status) => new RosterLine
            {
                PersonId = p.Id, NodeId = node?.Id ?? 0, Title = Commanders.Title(state, p), Rank = Commanders.RankName(state, p), Post = node?.Commander ?? p.Post ?? "",
                Grade = Commanders.Grade(p.Xp), Traits = TraitsText(book, p), TraitsTip = TraitsTip(book, p), Record = Record(p), Status = status, CanRelieve = node != null,
                // ((Rework F5) For the Commanders tab's sort and filters.)
                Name = (p.FamilyFirst ? p.Last + " " + p.First : p.Last + ", " + p.First), Navy = p.Navy, NavyName = Commanders.NavyOf(state, p).name, Xp = p.Xp,
                Kind = p.Status, Order = lines.Count, RankIndex = AdmiraltyList.RankIndex(p.RankKey),
            };
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level != CommandLevel.Theatre).OrderBy(n => n.Level).ThenBy(n => n.Id))
                if (Commanders.PersonOf(state, node) is CommanderPerson p)
                    lines.Add(Of(p, node, "At a post"));
            foreach (CommanderPerson p in staff.Reserve.OrderByDescending(p => p.Xp).ThenBy(p => p.Id))
                lines.Add(Of(p, null, $"Reserve (last: {p.Post ?? "none"})"));
            foreach (CommanderPerson p in staff.People.Where(p => p.Status == CommanderStatus.Lost).OrderBy(p => p.Id))
                lines.Add(Of(p, null, $"Lost ({p.Post ?? "at sea"})"));
            return lines;
        }

        // ((Rework Q1.8) A commander's portrait file (mod/portraits/manifest.json, the one fitting their navy, rank and era, never the one the
        // player chose), or null: no photo then.)
        // ((1.0.1 package 7, item 6: stored in the save) With "Use my pictures for the other commanders"
        // (PlayerCharacter.PicturesForCommanders), a commander of his side (his staff's) shows one of his own pictures (MinePicture) instead.
        public static string PortraitOf(CampaignState state, CommanderPerson person)
        {
            if (person == null)
                return null;
            if (state.Player?.PicturesForCommanders == true && Commanders.StaffOf(state)?.Person(person.Id) == person)
            {
                if (MinePicture(state, person) is string mine)
                    return mine;
            }
            CommanderBook book = Commanders.Book(state);
            return book.PortraitFile(book.Portrait(Commanders.NavyOf(state, person).id, person.RankKey, Commanders.Year(state), person.Id, PlayerCommander.ModFile(state.Player)));
        }

        // ((Item 6) The player's own pictures (My portraits): their file names, sorted, and the folder's path; Game/Session wires them (null in
        // the tests and before: none).)
        public static Func<IReadOnlyList<string>> MinePictures;
        public static Func<string> MineFolder;
        // (A commander's kept picture not in the list: told (Game/Session/Saves reads the folder again, once for it), the
        // list then asked again. Null: nothing told.)
        public static Action<string> MinePictureMissing;

        // ((Item 6) A commander's picture of the player's: the one drawn for them, kept (CommanderPerson.Picture), else one drawn now at random
        // among his pictures but the one he chose for himself (none there: none drawn yet). A picture since removed from the folder: null, the
        // navy's portrait (no new draw).
        public static string MinePicture(CampaignState state, CommanderPerson person)
        {
            IReadOnlyList<string> files = MinePictures?.Invoke();
            string folder = MineFolder?.Invoke();
            if (files == null || folder == null)
                return null;
            if (person.Picture == null)
            {
                string own = state.Player?.Portrait != null && state.Player.Portrait.StartsWith(PlayerCommander.MinePrefix, StringComparison.Ordinal)
                    ? System.IO.Path.GetFileName(state.Player.Portrait.Substring(PlayerCommander.MinePrefix.Length)) : null;
                List<string> pool = files.Where(f => !string.Equals(f, own, StringComparison.OrdinalIgnoreCase)).ToList();
                if (pool.Count == 0)
                    return null;
                person.Picture = pool[new Random(unchecked(person.Id * 7919 + pool.Count)).Next(pool.Count)];
            }
            if (!files.Contains(person.Picture, StringComparer.OrdinalIgnoreCase) && MinePictureMissing != null)
            {
                MinePictureMissing(person.Picture);
                files = MinePictures?.Invoke() ?? files;
            }
            return files.Contains(person.Picture, StringComparer.OrdinalIgnoreCase) ? System.IO.Path.Combine(folder, person.Picture) : null;
        }

        // The posts waiting for the player's pick (their nodes).
        public static List<CommandNode> Vacant(CampaignState state) =>
            Commanders.StaffOf(state)?.Replacements.Select(r => state.Command.Node(r.NodeId)).Where(n => n != null).ToList() ?? new List<CommandNode>();
    }
}
