using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1b, Career mode: rank is command) Promotion and relief in Career,
    // pure (State/CareerState, saved):
    // - (Medals drive promotion in Career) His promotion points are his awards' (Awards.Points) less what a relief took back
    //   (Points). Reaching the next rank's (Awards.PromotionPoints), HQ offers 1 to MostOffers open posts at that rank's level (Career.LevelOf),
    //   the default the one holding his flagship's group: a task group at Rear Admiral (lower half), formed from 2-3 task forces of
    //   one sector, his own task force among them (FormTaskGroup); a sector at Rear Admiral; a fleet at Vice Admiral; the theatre at Admiral and
    //   Fleet Admiral (Fleet Admiral's political choices come with package K: the same post now). The offer is a paper (CareerPaper) that
    //   waits for his choice (a fast-forward stop, the clock held by the UI, saved): Choose takes the post (Career.SetPlayerNode), his rank
    //   with it, and keeps his old task force as his flagship group inside the new command (moved into it when it was outside).
    // - (Relief: only the flagship rule, and only for a Captain or a task group's commander) His flagship sunk (his task
    //   force gone): relieved, one rank down (a Captain stays one), to another post HQ assigns at that rank's level (Relieve, ReliefPost: a
    //   Captain another task force of his side, his nation's and 3-5 ships first, the nearest to where he was; never game over), his promotion
    //   points set to the new rank's threshold (his awards all kept), a paper saying why. From a sector up a flagship lost is replaced, no
    //   relief. The earlier relief for 40 % of the command's warship value lost in 72 h is removed for now. A Captain's air base lost to the
    //   enemy: reassigned at his rank, no relief.
    // - His flagship (a hull, State/CareerState.FlagshipHullId): chosen when he takes a post (a task force's: its largest ship, Commanders.
    //   Flagship; a promotion keeps the one he had; else the largest of his command's ships), followed when she moves to another of his
    //   groups, chosen again when she leaves his command; her group is CampaignSim.FlagshipId (FlagshipGroupId).
    // Theatre Commander: nothing here runs (renown and the catalogue's tiers as today, Fleet Admiral by renown).
    internal static class Promotions
    {
        // (1-3 open posts offered)
        public const int MostOffers = 3;
        // (The promotion points a relief costs beyond the rank: below the new rank's step.)
        public const int ReliefCost = 30;

        public static bool On(CampaignState state) => Career.On(state) && state.CareerProgress != null && state.Command != null;

        // (His promotion points: his awards' less what a relief took back; his awards' in Theatre Commander.)
        public static int Points(CampaignState state) =>
            Math.Max(0, Awards.Points(state) - (Career.On(state) ? state.CareerProgress?.PointsForfeited ?? 0 : 0));

        // --- Each step -----------------------------------------------------------------------------------------------------------

        // (CampaignSim, each step after the awards) His flagship kept, a relief when due, else a promotion's offer when his points reach the next
        // rank's.
        public static void Tick(CampaignState state, IUnitCatalog catalog)
        {
            if (!On(state) || !state.Command.HasPost)
                return;
            CareerState career = state.CareerProgress;
            CommandTree tree = state.Command;
            CommandNode post = tree.PlayerNode;
            // (An older TEST save (Career before M1b): his rank read once from his post's level, so that a sector's
            // commander isn't a Captain.)
            if (!career.Seeded)
            {
                career.Seeded = true;
                if (post != null)
                    career.Rank = Math.Max(career.Rank, RankOfLevel(post.Level));
            }
            // (Where he was, for "the nearest" once his task force is gone.)
            if (At(state) is GeoPoint here)
                career.LastAt = here;
            if (post == null)
            {
                // (A relief that found no post: he waits for one, given as soon as one is free.)
                if (career.FlagshipPostId == -1)
                {
                    if (ReliefPost(state, catalog, career.Rank, null, career.LastAt, career.PostShips) is PostOffer waiting && Take(state, waiting, out CommandNode taken) == null)
                    {
                        ChooseFlagship(state, catalog, keep: false);
                        state.Tell(state.PlayerSideId, $"HQ gives you {Career.PostName(state, taken)}.", MessageKind.Fleet, MessageLevel.Notice, Where(state, taken), taken.MoverId)
                            .Stops(FastForwardStop.Career);
                        Awards.NotePost(state);
                    }
                    return;
                }
                // (His post is gone: his task force sunk, all of it.)
                string sunk = career.FlagshipHullId != 0 && GroupOfHull(state, career.FlagshipHullId) == null ? career.FlagshipName : null;
                Relieve(state, catalog, sunk != null ? $"Your flagship {sunk} was sunk and your command is no more." : "Your command is no more.");
                return;
            }
            // (A Captain's air base taken by the enemy: not his failure, another post at his rank, no relief.)
            if (post.Level == CommandLevel.Base && post.Lost)
            {
                Relieve(state, catalog, $"Your field, {post.Commander}, has fallen to the enemy.", demote: false);
                return;
            }
            string lost = KeepFlagship(state, catalog);
            if (lost != null)
            {
                // (His flagship sunk relieves a Captain (a task force) or a task group's commander only; from a sector up a new
                // flagship is chosen.)
                if (post.Level is CommandLevel.TaskForce or CommandLevel.TaskGroup)
                {
                    Relieve(state, catalog, $"Your flagship {lost} was sunk.");
                    return;
                }
                ChooseFlagship(state, catalog, keep: false);
                state.Tell(state.PlayerSideId, $"Your flagship {lost} was sunk: you hoist your flag in {career.FlagshipName ?? "another ship"}.", MessageKind.Fleet, MessageLevel.Notice);
            }
            // (His task force's ships, looked at only when no relief came this step: what a loss next step takes
            // is not yet counted off.)
            career.PostShips = post.Level == CommandLevel.TaskForce ? state.TaskForces.FirstOrDefault(t => t.Id == post.MoverId)?.Ships.Count ?? 0 : 0;
            // (The relief for 40 % of the command's warship value lost in 72 h is removed for now: no losses counted.)
            // ((Rework G4) Not before NextOfferAt: a promotion declined, or one just taken.)
            // ((Ranking up in less than a day was too easy) Nor before his time in the rank is
            // served (Earliest): the points go on counting meanwhile.)
            if (career.PendingOffer == null && Awards.Next(state) is var (rank, need) && Points(state) >= NeedNow(state, need)
                && state.Now >= Earliest(state, rank))
                Offer(state, catalog, rank);
        }

        // Rank is the next promotion, starting at 1. Count from the last promotion or relief.
        // At 0× every rank takes one day. Round fractional requirements up in both the preview and the offer.
        public static int DaysInRank(int rank, double multiplier = 1)
        {
            int days = rank <= 1 ? 2 : rank == 2 ? 3 : rank == 3 ? 4 : 2 + rank;
            return Math.Max(1, (int)Math.Ceiling(days * multiplier));
        }

        public static int DaysInRank(CampaignState state, int rank) =>
            DaysInRank(rank, state?.CareerProgress?.PromotionDays ?? 1);

        public static string Duration(int days) => days == 1 ? "1 day" : $"{days} days";

        public static int Threshold(int rank, double multiplier) =>
            (int)Math.Ceiling(Awards.PromotionPoints[Math.Max(0, Math.Min(rank, Awards.PromotionPoints.Length - 1))] * multiplier);

        public static int Threshold(CampaignState state, int rank) =>
            Threshold(rank, state?.CareerProgress?.PromotionPoints ?? 1);

        public static DateTime RankSince(CampaignState state)
        {
            DateTime since = state.Definition.start;
            foreach (ServiceEvent e in state.Service?.Events ?? Enumerable.Empty<ServiceEvent>())
                if ((e.Kind == "promotion" || e.Kind == "relief") && e.At > since)
                    since = e.At;
            return since;
        }

        // The earliest the promotion to `rank` can come.
        public static DateTime Earliest(CampaignState state, int rank) => TimeInGrade ? RankSince(state).AddDays(DaysInRank(state, rank)) : DateTime.MinValue;

        // (As Commanders.DrawTraits: off for the tests written before the rule, set by the test runners; its own tests turn it on.)
        internal static bool TimeInGrade = true;

        // "not before 4 Jun (3 days as Captain)" while his time in the rank is not served; null once it is.
        public static string NotBefore(CampaignState state, int rank)
        {
            DateTime earliest = Earliest(state, rank);
            if (state.Now >= earliest)
                return null;
            return $"not before {earliest.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)} ({Duration(DaysInRank(state, rank))} as {RankName(state, rank - 1)})";
        }

        // (The Service Record's line) "Not before 4 Jun: 3 days as Captain"; null once his days are served.
        public static string WaitLine(CampaignState state, int rank)
        {
            DateTime earliest = Earliest(state, rank);
            if (state.Now >= earliest)
                return null;
            return $"Not before {earliest.ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture)}: {Duration(DaysInRank(state, rank))} as {RankName(state, rank - 1)}";
        }

        // ((Rework G4) The points between `rank` and the one below it (Awards.PromotionPoints). ((1.0.1: x2 from 150, x2.5 from fleet to theatre, the last x1.2) Awards.Step:
        // 150 to 1,800 on the ladder, past its last rank (a promotion declined at the top) on by x1.2 a step, not the last step again.)
        public static int StepTo(int rank) => Awards.Step(rank);

        // Use the difference between rounded totals, including when a player accepts late.
        public static int StepTo(CampaignState state, int rank) =>
            rank < Awards.PromotionPoints.Length ? Threshold(state, rank) - Threshold(state, rank - 1)
                : (int)Math.Ceiling(StepTo(rank) * (state.CareerProgress?.PromotionPoints ?? 1));

        // ((1.0.1: four-figure thresholds since the new curve) Promotion points as shown: "1,049", "2,550".)
        public static string Figure(int points) => points.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);

        // ((Rework G4: a promotion can be declined: the player keeps the post at no cost and the offer comes back at the next
        // promotion step, so a submarine captain can stay one all war; it comes back after another step of points earned since declining) He
        // declines `paper`'s promotion: his rank and post kept, nothing lost; the offer comes back once he has earned another step of points
        // (StepTo its rank) beyond what he has now, past the ladder's last threshold too. Told, and a line of his record. Null when done.
        public static string Decline(CampaignState state, CareerPaper paper)
        {
            CareerState career = state.CareerProgress;
            if (!On(state) || paper == null || paper.Kind != CareerPaperKind.Promotion || !career.Papers.Contains(paper))
                return "No promotion waits.";
            career.Papers.Remove(paper);
            career.NextOfferAt = Points(state) + StepTo(state, paper.Rank);
            string rank = RankName(state, paper.Rank), post = state.Command.PlayerNode is CommandNode node ? Career.PostName(state, node) : "your command";
            state.Tell(state.PlayerSideId, $"You decline promotion to {rank} and keep {post}. HQ will ask again at {Figure(career.NextOfferAt)} promotion points.",
                MessageKind.Fleet, MessageLevel.Routine);
            state.Service?.Events.Add(new ServiceEvent { At = state.Now, Kind = "declined", Text = $"Declined promotion to {rank}: kept {post}" });
            return null;
        }

        // The rank a post's level goes with (Career.LevelOf the other way): a task force or air base 0, a task group 1, a sector 2, a fleet 3, the
        // theatre 4.
        public static int RankOfLevel(CommandLevel level) => level switch
        {
            CommandLevel.TaskGroup => 1,
            CommandLevel.Sector => 2,
            CommandLevel.Fleet => 3,
            CommandLevel.Theatre => PlayerCommander.AdmiralRank,
            _ => 0,
        };

        // The task force his flagship sails in (CampaignSim.FlagshipId), 0: none (Theatre Commander, no flagship, or she is outside his command).
        public static int FlagshipGroupId(CampaignState state)
        {
            if (!On(state) || state.CareerProgress.FlagshipHullId == 0)
                return 0;
            TaskForce group = GroupOfHull(state, state.CareerProgress.FlagshipHullId);
            return group != null && Career.Commands(state, group) ? group.Id : 0;
        }

        // --- The flagship ----------------------------------------------------------------------------------------------------------

        // His flagship followed: chosen for a new post, the same one kept in another of his groups, chosen again when she left his command.
        // Her name when she was sunk (gone from every group of his side), else null.
        private static string KeepFlagship(CampaignState state, IUnitCatalog catalog)
        {
            CareerState career = state.CareerProgress;
            CommandTree tree = state.Command;
            if (career.FlagshipPostId != tree.PlayerNodeId)
            {
                // (A post taken without a promotion: a start, the default, the test menu. A promotion sets FlagshipPostId itself, keeping hers.)
                ChooseFlagship(state, catalog, keep: false);
                return null;
            }
            if (career.FlagshipHullId == 0)
            {
                ChooseFlagship(state, catalog, keep: false);
                return null;
            }
            TaskForce group = GroupOfHull(state, career.FlagshipHullId);
            if (group == null)
            {
                string name = career.FlagshipName;
                career.FlagshipHullId = 0;
                career.FlagshipChosenIn = 0;
                return name ?? "your flagship";
            }
            // ((1.0.1 package 7, item 5) The ship he chose gone from the group he chose her in: his choice ends, the flagship worked out again.)
            if (career.FlagshipChosenIn != 0 && group.Id != career.FlagshipChosenIn)
            {
                career.FlagshipChosenIn = 0;
                ChooseFlagship(state, catalog, keep: false);
                return null;
            }
            if (!Career.Commands(state, group))
                ChooseFlagship(state, catalog, keep: false);
            return null;
        }

        // ((1.0.1 package 7, item 5, "Make flagship": any time, and kept) He shifts his flag to `ship`, a ship of
        // the group his flag flies in (FlagshipGroupId), at sea or in port: his flagship from now on (lost with her: a Captain's or a task group
        // commander's relief, Tick), kept through promotions and new posts until she leaves that group or sinks (FlagshipChosenIn, ChooseFlagship).
        // The formation's leader is not moved; the AI commanders' own flagships (CommandNode.FlagshipHullId) are untouched. Why not, else null.
        public static string MakeFlagship(CampaignState state, Hull ship)
        {
            if (!On(state) || ship == null)
                return "Only in Career.";
            TaskForce group = GroupOfHull(state, ship.Id);
            if (group == null || group.Id != FlagshipGroupId(state))
                return "Only a ship of the group your flag flies in.";
            CareerState career = state.CareerProgress;
            if (career.FlagshipHullId == ship.Id)
                return null;
            career.FlagshipHullId = ship.Id;
            career.FlagshipName = ship.Name;
            career.FlagshipChosenIn = group.Id;
            career.FlagshipPostId = state.Command.PlayerNodeId;
            return null;
        }

        // ((Item 5) The DETAILS panel's sand line once he has: "Capt. Harlan shifted his flag to USS Callaghan. If his flagship is sunk, he goes down
        // with her." (his rank and surname).)
        public static string FlagShiftedLine(CampaignState state, Hull ship)
        {
            string name = PlayerCommander.Of(state)?.Name?.Trim();
            string who = $"{PlayerCommander.RankName(state, true)} {(string.IsNullOrEmpty(name) ? PlayerCommander.Unnamed : name.Split(' ').Last())}";
            return $"{who} shifted his flag to {ship.Name}. If his flagship is sunk, he goes down with her.";
        }

        // ((Item 5) Whether `ship` is his flagship (Career, his flag in her).)
        public static bool IsHisFlagship(CampaignState state, Hull ship) => On(state) && ship != null && state.CareerProgress.FlagshipHullId == ship.Id;

        // His flagship for his post now: the one he has when `keep` and she is in his command, else his post's task force's largest ship, else
        // the largest of his command's ships (none: 0).
        private static void ChooseFlagship(CampaignState state, IUnitCatalog catalog, bool keep)
        {
            CareerState career = state.CareerProgress;
            CommandTree tree = state.Command;
            career.FlagshipPostId = tree.PlayerNodeId;
            // ((1.0.1 package 7, item 5: any time, and kept) The ship he chose, still in the group he chose her in and in his command: kept, whatever
            // the post (a promotion, a new post); else his choice is over.)
            if (career.FlagshipChosenIn != 0)
            {
                if (career.FlagshipHullId != 0 && GroupOfHull(state, career.FlagshipHullId) is TaskForce chosen && chosen.Id == career.FlagshipChosenIn && Career.Commands(state, chosen))
                    return;
                career.FlagshipChosenIn = 0;
            }
            if (keep && career.FlagshipHullId != 0 && GroupOfHull(state, career.FlagshipHullId) is TaskForce held && Career.Commands(state, held))
                return;
            CommandNode post = tree.PlayerNode;
            Hull best = null;
            if (post?.Level == CommandLevel.TaskForce && state.TaskForces.FirstOrDefault(t => t.Id == post.MoverId) is TaskForce own)
                best = Commanders.Flagship(catalog, own);
            else
            {
                double most = -1;
                foreach (TaskForce group in Command(state))
                    if (Commanders.Flagship(catalog, group) is Hull hull && hull.LoanedFor == 0 && Tonnes(catalog, hull) > most)
                    {
                        best = hull;
                        most = Tonnes(catalog, hull);
                    }
            }
            career.FlagshipHullId = best?.Id ?? 0;
            career.FlagshipName = best?.Name;
        }

        private static double Tonnes(IUnitCatalog catalog, Hull hull)
        {
            try
            {
                return catalog?.Ship(hull.UnitIni)?.DisplacementT ?? 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // --- Promotion ------------------------------------------------------------------------------------------------------------

        // (Reaching a rank offers 1-3 open posts, the default the one holding the player's flagship) The offer of posts for
        // `rank`, as a paper (a fast-forward stop). None open at that level (a campaign without sectors): his post kept, at the new rank.
        public static CareerPaper Offer(CampaignState state, IUnitCatalog catalog, int rank)
        {
            CareerState career = state.CareerProgress;
            var paper = new CareerPaper { Id = career.NextPaperId++, Kind = CareerPaperKind.Promotion, At = state.Now, Rank = rank, FromRank = career.Rank };
            List<PostOffer> offers = Offers(state, catalog, rank, out int chosen);
            if (offers.Count == 0 && state.Command.PlayerNode is CommandNode post)
                offers.Add(Of(state, post, "No other post is open at that level: you keep your command."));
            paper.Offers.AddRange(offers);
            paper.Default = Math.Max(0, Math.Min(chosen, offers.Count - 1));
            career.Papers.Add(paper);
            state.Tell(state.PlayerSideId, $"Promotion: {RankName(state, rank)}. HQ offers you {(offers.Count == 1 ? "a post" : $"{offers.Count} posts")}: choose your command.",
                MessageKind.Fleet, MessageLevel.Notice).Stops(FastForwardStop.Career, gain: true);
            return paper;
        }

        // The posts open at `rank`'s level, the one holding his flagship's group first (`chosen`: its index).
        public static List<PostOffer> Offers(CampaignState state, IUnitCatalog catalog, int rank, out int chosen)
        {
            chosen = 0;
            CommandTree tree = state.Command;
            TaskForce own = Own(state);
            CommandNode ownNode = own == null ? null : tree.NodeOf(own.Id);
            CommandNode home = ownNode ?? tree.PlayerNode;
            GeoPoint? at = At(state);
            var offers = new List<PostOffer>();
            switch (Career.LevelOf(rank))
            {
                // ((Rework G6: an air base commander can't command ships until promoted to sector commander) An air base's
                // commander keeps his field at the first promotion; Rear Admiral brings the sector.)
                case CommandLevel.TaskGroup when tree.PlayerNode?.Level == CommandLevel.Base:
                    offers.Add(Of(state, tree.PlayerNode, "You keep your field: a sector comes with the next promotion."));
                    break;
                case CommandLevel.TaskGroup:
                    foreach (CommandNode sector in ByDistance(state, tree.Nodes.Where(n => n.Level == CommandLevel.Sector), at, tree.SectorOf(home)))
                    {
                        if (TaskGroupIn(state, catalog, sector, own, at) is PostOffer offer)
                            offers.Add(offer);
                        if (offers.Count >= MostOffers)
                            break;
                    }
                    break;
                case CommandLevel.Sector:
                    offers.AddRange(ByDistance(state, tree.Nodes.Where(n => n.Level == CommandLevel.Sector), at, tree.SectorOf(home)).Take(MostOffers).Select(n => Of(state, n)));
                    break;
                case CommandLevel.Fleet:
                    offers.AddRange(ByDistance(state, tree.Fleets, at, tree.FleetOf(home)).Take(MostOffers).Select(n => Of(state, n)));
                    break;
                default:
                    if (tree.Root != null)
                        offers.Add(Of(state, tree.Root, rank >= PlayerCommander.AdmiralRank + 1 ? "The theatre: its political choices come later (the decision cards)." : null));
                    break;
            }
            return offers;
        }

        // A task group in `sector`: `own` (his task force) and the 1-2 nearest of the sector's other task forces (2-3 without his own); null when
        // the sector has too few.
        private static PostOffer TaskGroupIn(CampaignState state, IUnitCatalog catalog, CommandNode sector, TaskForce own, GeoPoint? at)
        {
            CommandTree tree = state.Command;
            int want = Career.TaskGroupMost - (own != null ? 1 : 0);
            List<TaskForce> others = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && t != own
                                                                  && tree.NodeOf(t.Id) is CommandNode n && tree.SectorOf(n) == sector)
                .OrderBy(t => at == null ? 0 : GeoPoint.DistanceNm(at.Value, t.Position)).ThenBy(t => t.Id).Take(want).ToList();
            if (others.Count + (own != null ? 1 : 0) < Career.TaskGroupLeast)
                return null;
            var offer = new PostOffer { Level = CommandLevel.TaskGroup, SectorId = sector.SectorId };
            if (own != null)
                offer.MoverIds.Add(own.Id);
            offer.MoverIds.AddRange(others.Select(t => t.Id));
            offer.Name = $"A task group in {sector.Commander}";
            offer.Line = TaskGroupLine(state, catalog, sector, own, others);
            return offer;
        }

        // A task group offer's line: his own group (his flagship's) with the others.
        // ((1.0.1 offer, players: "with CVBG Midway", Midway already sunk) Each group with its ships now and its flagship, a group's name never
        // changing as its ships are lost: "Escort Flotilla 2 (3 ships, Kurama)".)
        private static string TaskGroupLine(CampaignState state, IUnitCatalog catalog, CommandNode sector, TaskForce own, List<TaskForce> others)
        {
            CommandTree tree = state.Command;
            string names = string.Join(", ", others.Select(t => $"{t.Name} ({Ships(catalog, t)})"));
            return own != null
                ? $"{own.Name} (your flagship's, {Count(own.Ships.Count, "ship")}) with {names}{(tree.SectorOf(tree.NodeOf(own.Id)) == sector ? "" : $": {own.Name} joins them in {sector.Commander}")}."
                : $"{names}.";
        }

        private static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";

        // "3 ships, Kurama": its ships and its flagship (Commanders.Flagship) by its short name.
        private static string Ships(IUnitCatalog catalog, TaskForce group) =>
            Count(group.Ships.Count, "ship") + (Commanders.Flagship(catalog, group) is Hull flag && !string.IsNullOrEmpty(flag.Name) ? $", {Hull.ShortName(flag.Name)}" : "");

        // ((1.0.1 offer) The task group offers' lines made again from their groups as they are now, as the paper opens (Refresh).)
        private static void Relined(CampaignState state, IUnitCatalog catalog, CareerPaper paper)
        {
            TaskForce own = Own(state);
            foreach (PostOffer offer in paper.Offers.Where(o => o.Level == CommandLevel.TaskGroup && state.Command.SectorNode(o.SectorId) != null))
            {
                List<TaskForce> others = offer.MoverIds.Where(id => own == null || id != own.Id)
                    .Select(id => state.TaskForces.FirstOrDefault(t => t.Id == id)).Where(t => t != null).ToList();
                offer.Line = TaskGroupLine(state, catalog, state.Command.SectorNode(offer.SectorId), offer.MoverIds.Contains(own?.Id ?? 0) ? own : null, others);
            }
        }

        // An existing node on offer, with its line.
        private static PostOffer Of(CampaignState state, CommandNode node, string line = null)
        {
            CommandTree tree = state.Command;
            List<CommandNode> under = tree.Nodes.Where(n => n != node && Within(tree, n, node)).ToList();
            int groups = under.Count(n => n.Level == CommandLevel.TaskForce), bases = under.Count(n => n.Level == CommandLevel.Base && !n.Lost),
                sectors = under.Count(n => n.Level == CommandLevel.Sector);
            string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
            return new PostOffer
            {
                Level = node.Level,
                NodeId = node.Id,
                Name = Capital(Career.PostName(state, node)),
                // (Only the theatre post buys (G6): a fleet's line names its operations, not procurement.)
                Line = line ?? (node.Level == CommandLevel.Fleet ? $"{Count(sectors, "sector")}, {Count(groups, "task force")}, {Count(bases, "base")}; the operations board is yours."
                    : node.Level == CommandLevel.TaskForce ? $"{Count(state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId)?.Ships.Count ?? 0, "ship")}."
                    : $"{Count(groups, "task force")}, {Count(bases, "base")}."),
            };
        }

        // Whether an offer can still be taken (its nodes there, a task group's task forces still ours, in one sector or his own to move there).
        public static bool Valid(CampaignState state, PostOffer offer)
        {
            CommandTree tree = state.Command;
            if (offer == null || tree == null)
                return false;
            if (offer.Level != CommandLevel.TaskGroup)
                return tree.Node(offer.NodeId) is CommandNode node && (node.Level != CommandLevel.TaskForce || state.TaskForces.Any(t => t.Id == node.MoverId && t.Ships.Count > 0));
            CommandNode sector = tree.SectorNode(offer.SectorId);
            TaskForce own = Own(state);
            return sector != null && offer.MoverIds.Count >= Career.TaskGroupLeast
                   && offer.MoverIds.All(id => tree.NodeOf(id) is CommandNode n && (tree.SectorOf(n) == sector || own != null && id == own.Id));
        }

        // The paper's offers made again when one can no longer be taken (a task force sunk or moved while it waited). Returns the paper.
        public static CareerPaper Refresh(CampaignState state, IUnitCatalog catalog, CareerPaper paper)
        {
            if (paper == null || paper.Kind != CareerPaperKind.Promotion)
                return paper;
            if (paper.Offers.All(o => Valid(state, o)))
            {
                Relined(state, catalog, paper);
                return paper;
            }
            List<PostOffer> offers = Offers(state, catalog, paper.Rank, out int chosen);
            if (offers.Count == 0 && state.Command.PlayerNode is CommandNode post)
                offers.Add(Of(state, post, "No other post is open at that level: you keep your command."));
            paper.Offers.Clear();
            paper.Offers.AddRange(offers);
            paper.Default = Math.Max(0, Math.Min(chosen, offers.Count - 1));
            return paper;
        }

        // (The paper's choice) He takes `paper`'s offer `index` (its default when out of range): his new rank, the post (a task group formed
        // first), his flagship's group kept in it, the service record's line. Null when done, else why not (the offers made again: Refresh).
        public static string Choose(CampaignState state, IUnitCatalog catalog, CareerPaper paper, int index)
        {
            CareerState career = state.CareerProgress;
            if (!On(state) || paper == null || paper.Kind != CareerPaperKind.Promotion || !career.Papers.Contains(paper))
                return "No promotion waits.";
            // (Offers made again: the index he picked no longer means the post he saw; the paper comes back.)
            bool stale = paper.Offers.Any(o => !Valid(state, o));
            Refresh(state, catalog, paper);
            if (stale)
                return "That post is no longer open: the offers have been made again.";
            if (paper.Offers.Count == 0)
            {
                // (No post at all: the rank alone.)
                career.Rank = paper.Rank;
                career.HighestRank = Math.Max(career.HighestRank, paper.Rank);
                career.Papers.Remove(paper);
                career.NextOfferAt = Points(state) + StepTo(state, paper.Rank + 1);
                Awards.Promoted(state, $"Promoted {RankName(state, paper.Rank)}");
                return null;
            }
            PostOffer offer = paper.Offers[index >= 0 && index < paper.Offers.Count ? index : paper.Default];
            if (!Valid(state, offer))
                return "That post is no longer open: the offers have been made again.";
            TaskForce own = Own(state);
            int was = career.Rank;
            career.Rank = paper.Rank;
            string refused = Take(state, offer, out CommandNode node, own);
            if (refused != null)
            {
                career.Rank = was;
                return refused;
            }
            // ((Rework G6) Kept for the end of the war's Your career.)
            career.HighestRank = Math.Max(career.HighestRank, paper.Rank);
            // (His old task force stays his flagship group: her post the new one, no new choice.)
            ChooseFlagship(state, catalog, keep: true);
            career.Papers.Remove(paper);
            // ((Rework G4: accepting gives one rank and the next offer waits a full step) A late acceptance brings no second offer at
            // once: the next comes a step of points on.)
            career.NextOfferAt = Points(state) + StepTo(state, paper.Rank + 1);
            string rank = RankName(state, paper.Rank);
            state.Tell(state.PlayerSideId, $"Promoted {rank}: you take command of {Career.PostName(state, node)}.", MessageKind.Fleet, MessageLevel.Notice, Where(state, node), node.MoverId);
            Awards.Promoted(state, $"Promoted {rank}: {Career.PostName(state, node)}");
            Awards.NotePost(state);
            return null;
        }

        // An offer taken as his post (a task group formed; his flagship's group moved into the new command when outside it). `own`: the task
        // force to keep inside it. Null when done.
        private static string Take(CampaignState state, PostOffer offer, out CommandNode node, TaskForce own = null)
        {
            CommandTree tree = state.Command;
            node = null;
            if (offer.Level == CommandLevel.TaskGroup)
            {
                CommandNode sector = tree.SectorNode(offer.SectorId);
                foreach (int id in offer.MoverIds)
                    if (tree.NodeOf(id) is CommandNode member && tree.SectorOf(member) != sector)
                        tree.AssignToSector(state, id, offer.SectorId);
                string name = $"TG {state.TaskForces.FirstOrDefault(t => t.Id == offer.MoverIds[0])?.Name ?? sector?.Commander}";
                string refused = tree.FormTaskGroup(state, offer.MoverIds, name, out node);
                if (refused != null)
                    return refused;
            }
            else
                node = tree.Node(offer.NodeId);
            if (node == null)
                return "No such command.";
            // (The old task force stays as the flagship group inside the new command: into its nearest sector when outside.)
            if (own != null && node.Level is CommandLevel.Sector or CommandLevel.Fleet && tree.NodeOf(own.Id) is CommandNode ownNode && !Within(tree, ownNode, node))
            {
                CommandNode into = node.Level == CommandLevel.Sector ? node : ByDistance(state, tree.SectorsOf(node), own.Position, null).FirstOrDefault();
                if (into != null)
                    tree.AssignToSector(state, own.Id, into.SectorId);
            }
            return Career.SetPlayerNode(state, node, tell: false);
        }

        // --- Relief ---------------------------------------------------------------------------------------------------------------

        // Relieved (`why`): one rank down (a Captain stays one), his promotion points set to that rank's threshold, a post at its level given
        // (ReliefPost; none free: he waits for one), a promotion's offer withdrawn, the paper and the record's line. Never game over.
        // (`demote` false: reassigned, not relieved (his air base fallen): his rank and points kept, the paper says so.)
        public static CareerPaper Relieve(CampaignState state, IUnitCatalog catalog, string why, bool demote = true)
        {
            if (!On(state))
                return null;
            CareerState career = state.CareerProgress;
            CommandTree tree = state.Command;
            CommandNode old = tree.PlayerNode;
            GeoPoint? at = At(state) ?? (old != null ? Where(state, old) : null) ?? career.LastAt;
            int from = career.Rank, rank = demote ? Math.Max(0, from - 1) : from;
            if (demote)
            {
                int threshold = Threshold(state, rank);
                // (And ReliefCost more: a relief costs points even at a rank's step (a Captain's below 0 is
                // a debt the next awards pay off first).)
                career.PointsForfeited += Math.Max(0, Points(state) - threshold) + ReliefCost;
                career.Papers.RemoveAll(p => p.Kind == CareerPaperKind.Promotion);
                career.LastRelief = state.Now;
                // ((Rework G4) A declined offer's wait goes with the points: the thresholds alone again.)
                career.NextOfferAt = 0;
            }
            career.Rank = rank;
            career.FlagshipHullId = 0;
            career.FlagshipName = null;
            var paper = new CareerPaper
            {
                Id = career.NextPaperId++, Kind = demote ? CareerPaperKind.Relief : CareerPaperKind.Reassigned, At = state.Now, Rank = rank, FromRank = from, Why = why,
            };
            PostOffer post = ReliefPost(state, catalog, rank, old, at, career.PostShips);
            CommandNode taken = null;
            if (post == null || Take(state, post, out taken) != null)
            {
                // (Nothing free at that level: he waits; everything runs under its commanders meanwhile, Tick gives him the first post free.
                // (A task group he leaves is broken up first, as SetPlayerNode does.)
                if (old?.Level == CommandLevel.TaskGroup)
                    tree.Disband(old);
                if (old != null)
                    tree.PlayerNodeId = -1;
                career.FlagshipPostId = -1;
                taken = null;
            }
            else
                ChooseFlagship(state, catalog, keep: false);
            if (taken != null)
                paper.Offers.Add(Of(state, taken));
            career.Papers.Add(paper);
            string rankName = RankName(state, rank);
            string given = taken != null ? $"you are given {Career.PostName(state, taken)}" : "no command is free: you wait at HQ for one";
            string line = !demote ? $"New orders: {given}." : from > rank ? $"Relieved of command and reduced to {rankName}: {given}." : $"Relieved of command: {given}.";
            state.Tell(state.PlayerSideId, $"{line} {why}", MessageKind.Fleet, demote ? MessageLevel.Alert : MessageLevel.Notice, taken != null ? Where(state, taken) : null, taken?.MoverId ?? 0)
                .Stops(FastForwardStop.Career);
            if (demote)
                Awards.Relieved(state, $"Relieved ({why.TrimEnd('.')}): {(taken != null ? Career.PostName(state, taken) : "waiting for a post")}, {rankName}");
            else
                state.Service?.Events.Add(new ServiceEvent { At = state.Now, Kind = "reassigned", Text = $"Reassigned ({why.TrimEnd('.')}): {(taken != null ? Career.PostName(state, taken) : "waiting for a post")}" });
            if (taken != null)
                Awards.NotePost(state);
            return paper;
        }

        // (One rank down to another post; a Captain gets another task force) The post a relieved commander is given at `rank`'s level, away from
        // `old` when another is open: a Captain the task force of his side best suited (not a carrier group, his nation's, 3-5 ships, the nearest
        // to `at`; his old one only when there is no other); a task group from 2-3 task forces of the nearest other sector (no sector has two: a
        // task force, at his rank); the nearest other
        // sector or fleet; the theatre. Null: none.
        // (`mostShips` (above 0): a Captain's new task force no bigger than the one he lost; none that small, the
        // smallest (a post rather than none).)
        public static PostOffer ReliefPost(CampaignState state, IUnitCatalog catalog, int rank, CommandNode old, GeoPoint? at, int mostShips = 0)
        {
            CommandTree tree = state.Command;
            bool Away(CommandNode n) => old == null || (n.Id != old.Id && !Within(tree, n, old));
            switch (Career.LevelOf(rank))
            {
                case CommandLevel.TaskForce:
                {
                    string nation = PlayerCommander.Of(state)?.Nation;
                    var groups = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && tree.NodeOf(t.Id) != null).ToList();
                    TaskForce pick = groups.OrderBy(t => Away(tree.NodeOf(t.Id)) ? 0 : 1)
                        .ThenBy(t => mostShips <= 0 || t.Ships.Count <= mostShips ? 0 : t.Ships.Count)
                        .ThenBy(t => Commanders.CarrierGroup(state, t) ? 1 : 0)
                        .ThenBy(t => nation == null || string.Equals(NationOf(state, catalog, t), nation, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                        .ThenBy(t => t.Ships.Count >= Career.PostLeastShips && t.Ships.Count <= Career.PostMostShips ? 0 : 1)
                        .ThenBy(t => at == null ? 0 : GeoPoint.DistanceNm(at.Value, t.Position)).ThenBy(t => t.Id).FirstOrDefault();
                    return pick == null ? null : Of(state, tree.NodeOf(pick.Id));
                }
                case CommandLevel.TaskGroup:
                    foreach (CommandNode sector in ByDistance(state, tree.Nodes.Where(n => n.Level == CommandLevel.Sector), at, null).OrderBy(s => Away(s) ? 0 : 1))
                        if (TaskGroupIn(state, catalog, sector, null, at) is PostOffer offer)
                            return offer;
                    // (No sector with two task forces: a task force meanwhile, at his rank.)
                    return ReliefPost(state, catalog, 0, old, at);
                case CommandLevel.Sector:
                    return ByDistance(state, tree.Nodes.Where(n => n.Level == CommandLevel.Sector), at, null).OrderBy(s => Away(s) ? 0 : 1).Select(n => Of(state, n)).FirstOrDefault();
                case CommandLevel.Fleet:
                    return ByDistance(state, tree.Fleets, at, null).OrderBy(s => Away(s) ? 0 : 1).Select(n => Of(state, n)).FirstOrDefault();
                default:
                    return tree.Root == null ? null : Of(state, tree.Root);
            }
        }

        private static string NationOf(CampaignState state, IUnitCatalog catalog, TaskForce group)
        {
            try
            {
                return catalog == null ? group.Nation : Flags.OfTaskForce(state, catalog, group, group.Nation);
            }
            catch (Exception)
            {
                return group.Nation;
            }
        }

        // --- Papers --------------------------------------------------------------------------------------------------------------

        // A relief's or a reassignment's paper read (CONTINUE): put away. (A promotion's goes with its choice: Choose.)
        public static void Read(CampaignState state, CareerPaper paper)
        {
            if (paper != null && paper.Kind != CareerPaperKind.Promotion)
                state.CareerProgress?.Papers.Remove(paper);
        }

        // --- Reading ------------------------------------------------------------------------------------------------------------

        // "Rear Admiral (lower half)" in his navy's words.
        public static string RankName(CampaignState state, int rank) =>
            PlayerCommander.RankName(state.Definition, PlayerCommander.NavyOf(state, PlayerCommander.Of(state)), state.PlayerSideId, rank, Commanders.Year(state));

        // ((1.0.1 package 5: the bar and the numbers said one figure, the line another) The points the next rank's offer
        // really waits for (Check's gate): the table's `need`, or NextOfferAt when a promotion declined or taken late put it higher.
        public static int NeedNow(CampaignState state, int need) => Math.Max(need, state.CareerProgress?.NextOfferAt ?? 0);

        // (The same) The progress bar's span to the next rank `nextRank` (Awards.Next's `need`): from the table's threshold of his rank to the
        // table's `need`; with NextOfferAt higher, from a step below it (StepTo the next rank: where he declined or was promoted) to it. For
        // the Career panel's and the top bar's figures and bars.
        public static (int From, int Need) Bar(CampaignState state, int rank, int nextRank, int need)
        {
            int now = NeedNow(state, need);
            return now > need ? (now - StepTo(state, nextRank), now) : (Threshold(state, rank), need);
        }

        // (The Career panel's progress line) "120 / 140 promotion points" and what it brings, by the real rule.
        public static string ProgressLine(CampaignState state)
        {
            if (!Career.On(state))
                return null;
            if (state.CareerProgress?.PendingOffer is CareerPaper waiting)
                return $"Promoted {RankName(state, waiting.Rank)}: a post waits for your choice.";
            if (!(Awards.Next(state) is var (rank, need)))
                return "The top of the ladder.";
            // ((Rework G4) A promotion declined, or one just taken late: the offer waits for NextOfferAt.)
            need = NeedNow(state, need);
            // (And his time in the rank, while it is not served.)
            string when = NotBefore(state, rank) is string wait ? $" and {wait}" : "";
            // ((Rework G6) An air base's commander keeps his field at his first promotion: Offers.)
            if (state.Command?.PlayerNode?.Level == CommandLevel.Base && Career.LevelOf(rank) == CommandLevel.TaskGroup)
                return $"Next: {RankName(state, rank)} at {Figure(need)} promotion points{when}; you keep your field.";
            return $"Next: {RankName(state, rank)} at {Figure(need)} promotion points{when}, {Awards.PostOf(rank)}; HQ then offers you up to {MostOffers} posts.";
        }

        // --- Helpers -------------------------------------------------------------------------------------------------------------

        // His command's task forces (convoys apart).
        private static IEnumerable<TaskForce> Command(CampaignState state) =>
            state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t));

        // The group of his side a hull sails in, else null.
        private static TaskForce GroupOfHull(CampaignState state, int hullId) =>
            hullId == 0 ? null : state.TaskForces.FirstOrDefault(t => state.IsPlayerSide(t.SideId) && t.Ships.Any(h => h.Id == hullId));

        // His own task force: his flagship's group in his command, else his post's when it is a task force (null: none, an air base's post).
        public static TaskForce Own(CampaignState state)
        {
            if (GroupOfHull(state, state.CareerProgress.FlagshipHullId) is TaskForce flagship && Career.Commands(state, flagship) && flagship.Convoy == null)
                return flagship;
            CommandNode post = state.Command.PlayerNode;
            return post?.Level == CommandLevel.TaskForce ? state.TaskForces.FirstOrDefault(t => t.Id == post.MoverId && t.Ships.Count > 0) : null;
        }

        // Where he is: his flagship's group, else his post's place.
        internal static GeoPoint? At(CampaignState state)
        {
            if (Own(state) is TaskForce own)
                return own.Position;
            return state.Command.PlayerNode is CommandNode post ? Where(state, post) : null;
        }

        private static GeoPoint? Where(CampaignState state, CommandNode node) =>
            node.Level == CommandLevel.TaskForce && state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group ? group.Position
            : node.Level == CommandLevel.Base && state.Base(node.BaseId) is BaseDefinition b ? state.Position(b) : (GeoPoint?)null;

        // Whether `node` is `above` or under it.
        private static bool Within(CommandTree tree, CommandNode node, CommandNode above)
        {
            for (int guard = 0; node != null && guard < 64; guard++)
            {
                if (node.Id == above.Id)
                    return true;
                node = tree.Superior(node);
            }
            return false;
        }

        // Nodes (sectors, fleets) ordered: `first` (when among them), then by the distance from `at` to the nearest task force or base under each
        // (those with none last), then by id.
        private static IEnumerable<CommandNode> ByDistance(CampaignState state, IEnumerable<CommandNode> nodes, GeoPoint? at, CommandNode first)
        {
            CommandTree tree = state.Command;
            var places = tree.Nodes.Where(n => n.Level is CommandLevel.TaskForce or CommandLevel.Base).Select(n => (Node: n, At: Where(state, n)))
                .Where(x => x.At != null).ToList();
            double Distance(CommandNode node) => at == null ? 0
                : places.Where(p => Within(tree, p.Node, node)).Select(p => GeoPoint.DistanceNm(at.Value, p.At.Value)).DefaultIfEmpty(double.MaxValue).Min();
            return nodes.ToList().OrderBy(n => first != null && n.Id == first.Id ? 0 : 1).ThenBy(Distance).ThenBy(n => n.Id);
        }

        private static string Capital(string text) => string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1);

        // --- (Rework M1b) The test menu's Career shortcuts (UI/Cheats), here to be tested ------------------------------------------

        // "Give 50 promotion points": points without an award (testing only: the points a relief took back lowered, below zero).
        public static string TestGivePoints(CampaignState state, int points)
        {
            if (!On(state))
                return "Career only.";
            state.CareerProgress.PointsForfeited -= points;
            return $"{Figure(points)} promotion points given: {Figure(Points(state))} now" + (Awards.Next(state) is var (_, need) ? $", the next rank at {Figure(need)}." : ".");
        }

        // "Sink my flagship": she goes down (off her group; the group with her when she was its last ship): the next step relieves a Captain or
        // a task group's commander, or puts a higher commander's flag in another ship.
        public static string TestSinkFlagship(CampaignState state)
        {
            if (!On(state) || !(GroupOfHull(state, state.CareerProgress.FlagshipHullId) is TaskForce group))
                return "No flagship to sink (Career only).";
            Hull hull = group.Ships.First(h => h.Id == state.CareerProgress.FlagshipHullId);
            group.Ships.Remove(hull);
            if (group.Ships.Count == 0)
                state.TaskForces.Remove(group);
            CommandLevel? level = state.Command.PlayerNode?.Level;
            return $"{hull.Name} sunk: " + (level is CommandLevel.TaskForce or CommandLevel.TaskGroup
                ? "you are relieved at the next step." : "from a sector up, a new flagship is chosen at the next step (no relief).");
        }
    }
}
