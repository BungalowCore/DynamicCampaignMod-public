using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework M1a, Career mode: rank is command) Career's core rules, pure: the mode
    // (CampaignState.Mode, fixed at the start, old saves Theatre Commander), the player's post (one node of F's command tree, CommandTree.
    // PlayerNodeId: a task force at Captain, a task group at Rear Admiral (lower half), a sector at Rear Admiral, a fleet at Vice Admiral, the
    // Theatre above: LevelOf), and the one check every order goes through (Commands, CommandsBase, CommandsSquadron, CommandsConvoy): orders
    // only inside the post; everything outside it is run by the AI commanders (CommandTree.Effective: Automatic) and may be looked at, never
    // ordered (OutsideText, the line the panels show). In Theatre Commander every check is the old "one of the player's side".
    internal static class Career
    {
        // A task group: 2 to 3 task forces (CommandTree.FormTaskGroup).
        public const int TaskGroupLeast = 2, TaskGroupMost = 3;
        // ((Rework G6: only the theatre commander can buy, anything lower can ask) The rank (campaign.json "ranks", from 0) of the
        // post that buys: the theatre's. (The rule goes by the post: MayBuy.)
        public const int ShipyardRank = 4;
        // (Section 5's table, "Captain: one task force (3-5 ships)") The size of the task force a Career post is given when none was picked
        // (DefaultPost, until M1c's starts).
        public const int PostLeastShips = 3, PostMostShips = 5;

        public static bool On(CampaignState state) => state?.Mode == CampaignMode.Career;

        // (Section 5's table) The level of the tree a rank (its index in campaign.json "ranks") commands: Captain a task force, Rear Admiral
        // (lower half) a task group, Rear Admiral a sector, Vice Admiral a fleet, Admiral and Fleet Admiral the Theatre.
        public static CommandLevel LevelOf(int rank) => rank switch
        {
            <= 0 => CommandLevel.TaskForce,
            1 => CommandLevel.TaskGroup,
            2 => CommandLevel.Sector,
            3 => CommandLevel.Fleet,
            _ => CommandLevel.Theatre,
        };

        // The player's post: null in Theatre Commander, or when it is gone.
        public static CommandNode PlayerNode(CampaignState state) => On(state) ? state.Command?.PlayerNode : null;

        // (An API to set the player's node, used by M1b and M1c, kept saved.) The player takes `node` as his post
        // (any node of his tree: a task force, a task group, an air base, a sector, a fleet, the Theatre): saved with the tree; what
        // leaves his command is handed to its commanders and what comes into it is his at once (CommandTree.Sync). Its named commander, if it
        // had one, goes to the reserve (Commanders.Sync: the player is its commander now). Told when `tell`. Null when done, else why not.
        public static string SetPlayerNode(CampaignState state, CommandNode node, bool tell = true)
        {
            CommandTree tree = state?.Command;
            if (!On(state) || tree == null)
                return "Only a Career campaign has a post.";
            if (node == null || tree.Node(node.Id) != node)
                return "No such command.";
            if (node.Level == CommandLevel.TaskForce && !state.TaskForces.Any(t => t.Id == node.MoverId && t.Ships.Count > 0))
                return $"{node.Commander} is no longer afloat.";
            if (node.Level == CommandLevel.Base && node.Lost)
                return $"{node.Commander} is the enemy's now.";
            // ((Rework P9, D) What was his before this post (none: his first post, nothing carries on), read before the task group he leaves is
            // broken up.)
            HashSet<int> was = tree.PlayerNode is CommandNode before && before != node ? new HashSet<int>(tree.Nodes.Where(tree.Inside).Select(n => n.Id)) : null;
            // ((M1a) A task group exists only as the player's post: the one he leaves is broken up, its task forces back under
            // its sector (CommandTree.Disband).)
            if (tree.PlayerNode is CommandNode left && left != node && left.Level == CommandLevel.TaskGroup)
                tree.Disband(left);
            tree.PlayerNodeId = node.Id;
            // (His post is his: no detach to undo, no work of a commander's left on it.)
            node.Detached = false;
            node.Setting = Automation.Inherit;
            if (was != null && CarryOnRules)
            {
                CarryOn(tree, node, was);
                tree.IdleToTell = IdleLine;
            }
            tree.Sync(state);
            if (tell)
                state.Tell(state.PlayerSideId, $"You take command of {PostName(state, node)}.", MessageKind.Fleet, MessageLevel.Notice, Where(state, node), node.MoverId);
            return null;
        }

        // ((Tests) Off: today's rule (everything that comes into his post is his, under his direct control, its work dropped), to show its tests fail.)
        internal static bool CarryOnRules = true;

        // ((P9, Tests) D4 alone off: a fleet carried on may start operations of its own again (Sim/AdmiraltyHeld.StartHeld), the rest of
        // the carry-on kept, to show NoNewOperationFromACarriedOnFleet fails.)
        internal static bool CarriedOnStartsNothing = true;

        // ((Rework P9, D: everything carries on) A new post taken over another (a promotion, a relief, a new post; `was`: the
        // nodes that were his before): what comes into it from outside keeps its commanders and its work. Only the TOPMOST such nodes (their
        // parent is his post, or was his already) are set Automatic and marked CarriedOn; what is under them keeps its own setting and follows
        // them. One with a setting of its own keeps it (Automatic: marked; Manual: his, as he left it). His post itself, and a task group's own
        // task forces (formed for him by the promotion: Promotions.Take), are his. The allied operations held by what comes in run to their end
        // (HeldOperation.Inherited: Sim/AdmiraltyHeld). He takes groups back one by one (CommandTree.Set, which clears the mark).
        private static void CarryOn(CommandTree tree, CommandNode post, HashSet<int> was)
        {
            bool Came(CommandNode n) => n != null && n != post && !was.Contains(n.Id) && tree.Inside(n);
            foreach (CommandNode n in tree.Nodes)
            {
                if (!Came(n) || Came(tree.Superior(n)))
                    continue;
                if (post.Level == CommandLevel.TaskGroup && n.ParentId == post.Id && n.Level == CommandLevel.TaskForce)
                    continue;
                // (A group already working for him, sent to follow him (CommandTree.Help) or sailing to join him (Reinforcing), is his: G9-6's
                // "a promotion makes it his" stands.)
                if (n.MoverId != 0 && (n.MoverId == tree.Help?.HelperId || tree.Reinforcing.Contains(n.MoverId)))
                    continue;
                // ((1.0.3, A4) Not a base: below.)
                if (n.Level == CommandLevel.Base)
                    continue;
                if (n.Setting == Automation.Inherit)
                    n.Setting = Automation.Automatic;
                if (n.Setting == Automation.Automatic)
                    n.CarriedOn = true;
            }
            // ((1.0.3, A4: bases come to you; bases in the new command are under his direct control at once, only
            // task forces carry on as before) Every base that comes into his post, at any depth (a sector's own, or under a fleet's sectors
            // carried on), is his, under his direct control: Manual of its own where it would run Automatic (its own setting, or a carried-on
            // sector above it), else left to follow his post; its commander's flights up are recalled at the next step
            // (AI/BaseCommand.DropUncommanded).)
            foreach (CommandNode n in tree.Nodes)
                if (n.Level == CommandLevel.Base && Came(n))
                {
                    if (n.Setting == Automation.Automatic || tree.Automatic(n))
                        n.Setting = Automation.Manual;
                    n.CarriedOn = false;
                }
            // (What was his stays his: his old post (or its topmost groups), now under a node carried on, set Manual where it would follow that
            // commander: his flagship's task force moved into a sector of his new fleet, his old task force under a fleet at the theatre post.)
            foreach (CommandNode n in tree.Nodes)
                if (n != post && was.Contains(n.Id) && tree.Inside(n) && !was.Contains(tree.Superior(n)?.Id ?? -1) && n.Setting == Automation.Inherit && tree.Automatic(n))
                    n.Setting = Automation.Manual;
            foreach (HeldOperation held in tree.Held)
                if (tree.Node(held.HolderId) is CommandNode holder && tree.Inside(holder) && !was.Contains(holder.Id))
                    held.Inherited = true;
        }

        // ((Rework P9, D3: "a carried-on group whose job ends with nobody to give it a new one comes to him") At the commanders' round: a task
        // force carried on into his post whose superior is the player himself (no commander between them runs: CommandTree.PlayerIsSuperior),
        // with no work left and nothing under way (no chase, no trip home) goes back to his own (Inherit: his direct control, as his own groups;
        // the organigram's Automatic mark goes). Below the theatre post and at it.
        public static void CarriedOnDone(CampaignState state)
        {
            CommandTree tree = state?.Command;
            if (!On(state) || tree == null || !tree.HasPost || !CarryOnRules)
                return;
            var idle = new List<string>();
            foreach (CommandNode n in tree.Nodes)
            {
                if (!n.CarriedOn || n.Level != CommandLevel.TaskForce || !tree.Inside(n) || !tree.PlayerIsSuperior(n) || n.Work != null
                    || tree.Memory?.TaskOf(n.MoverId) != null)
                    continue;
                n.Setting = Automation.Inherit;
                n.CarriedOn = false;
                if (tree.IdleToTell && state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId) is TaskForce group)
                    idle.Add(group.Name);
            }
            // ((P9: plus one Routine line saying it is now his) The first round after a promotion: the inherited groups
            // with nothing to carry on (no work, nothing under way) come to him as built, told in one Routine line naming them all; nothing to
            // tell when none came so. A group whose work ends later comes to him quietly, as built.)
            if (tree.IdleToTell)
            {
                tree.IdleToTell = false;
                if (idle.Count > 0)
                    state.Tell(state.PlayerSideId, IdleLineOf(idle), MessageKind.Fleet, MessageLevel.Routine);
            }
        }

        // ((P9; Tests) Off: no line for the idle groups a promotion brings (the build before it), to show its tests fail.)
        internal static bool IdleLine = true;

        // ((P9) The line: "DESRON 15 came to you with no orders to carry on: it is yours to command." / "DESRON 15 and PHM Squadron
        // 1 came to you with no orders to carry on: they are yours to command.")
        internal static string IdleLineOf(IList<string> names)
        {
            string listed = names.Count <= 1 ? names.FirstOrDefault() ?? "" : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[names.Count - 1]}";
            return $"{listed} came to you with no orders to carry on: {(names.Count == 1 ? "it is" : "they are")} yours to command.";
        }

        // ((Rework M1a) Each step, from CommandTree.Sync) A Career campaign without a post yet (a new game until M1c's starts, which give one)
        // gets the default (DefaultPost), told. A post that is gone (its task force sunk or merged away) stays so: everything runs under the AI
        // commanders until M1b's relief gives him another (no game over).
        public static void Sync(CampaignState state)
        {
            CommandTree tree = state?.Command;
            if (!On(state) || tree == null || tree.HasPost)
                return;
            // ((Rework M1c; Rework M1d: skip Career.Sync's default post when a start is pending) A start chosen
            // on the setup screen is taken right after the state is made (Sim/GameStart.Apply, CareerStarts.Apply) and tells its own "You take
            // command": no default given, nor told, meanwhile.)
            if (state.CareerStartPending)
                return;
            CommandNode post = DefaultPost(state);
            if (post == null)
                return;
            tree.PlayerNodeId = post.Id;
            post.Detached = false;
            post.Setting = Automation.Inherit;
            state.Tell(state.PlayerSideId, $"You take command of {PostName(state, post)}.", MessageKind.Fleet, MessageLevel.Notice, Where(state, post), post.MoverId);
        }

        // (Career always starts as a Captain with one task force) Until M1c's starts: the first task force of the side (by id) of
        // PostLeastShips to PostMostShips ships, not a convoy, in a sector when the campaign has sectors; else the first with ships.
        public static CommandNode DefaultPost(CampaignState state)
        {
            CommandTree tree = state.Command;
            var groups = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0)
                .Select(t => (Group: t, Node: tree.NodeOf(t.Id))).Where(x => x.Node != null).OrderBy(x => x.Group.Id).ToList();
            return groups.Where(x => x.Group.Ships.Count >= PostLeastShips && x.Group.Ships.Count <= PostMostShips)
                       .OrderBy(x => tree.SectorOf(x.Node) == null ? 1 : 0).Select(x => x.Node).FirstOrDefault()
                   ?? groups.Select(x => x.Node).FirstOrDefault();
        }

        // "TF Kidd (a task force)", "the Sea of Japan (a sector)".
        public static string PostName(CampaignState state, CommandNode node) => node?.Level switch
        {
            CommandLevel.TaskForce => $"{node.Commander} (a task force)",
            CommandLevel.TaskGroup => $"{node.Commander} (a task group)",
            CommandLevel.Base => $"{node.Commander} (an air base)",
            CommandLevel.Sector => $"{node.Commander} (a sector)",
            CommandLevel.Fleet => $"{node.Commander} (a fleet)",
            CommandLevel.Theatre => "the theatre",
            _ => "a command",
        };

        // ((Rework M1g-2: "DESRON 12 · 4 ships · GIUK Gap sector") A post as the Career panel's Command line
        // shows it: its name, the ships under it (a task force, a task group, a sector) and, for a post inside a sector, that sector.
        public static string PostSummary(CampaignState state, CommandNode node)
        {
            if (node == null)
                return null;
            CommandTree tree = state.Command;
            var parts = new List<string> { PostName(state, node) };
            int ships = PostShips(state, node);
            if (ships > 0)
                parts.Add($"{ships} ship{(ships == 1 ? "" : "s")}");
            if (node.Level != CommandLevel.Sector && node.Level != CommandLevel.Fleet && node.Level != CommandLevel.Theatre
                && tree?.SectorOf(node)?.SectorId is string sectorId
                && state.Definition?.sectors?.FirstOrDefault(s => s.id == sectorId)?.name is string sector)
                parts.Add($"{sector} sector");
            return string.Join(" · ", parts);
        }

        // ((Rework M1g-3) The ships under a post (a task force, a task group, a sector: every task force below it); 0 for
        // the others. What the Career panel's Command line counts, and what its refresh watches.
        public static int PostShips(CampaignState state, CommandNode node)
        {
            CommandTree tree = state?.Command;
            if (node == null || tree == null || !(node.Level == CommandLevel.TaskForce || node.Level == CommandLevel.TaskGroup || node.Level == CommandLevel.Sector))
                return 0;
            var movers = new HashSet<int>();
            var seen = new HashSet<int>();
            void Walk(CommandNode n)
            {
                if (n == null || !seen.Add(n.Id))
                    return;
                if (n.MoverId != 0)
                    movers.Add(n.MoverId);
                foreach (CommandNode child in tree.Children(n))
                    Walk(child);
            }
            Walk(node);
            return state.TaskForces.Where(t => movers.Contains(t.Id)).Sum(t => t.Ships.Count);
        }

        private static GeoPoint? Where(CampaignState state, CommandNode node) =>
            node.Level == CommandLevel.TaskForce && state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group ? group.Position
            : node.Level == CommandLevel.Base && state.Base(node.BaseId) is BaseDefinition b ? state.Position(b) : (GeoPoint?)null;

        // --- The one check every order goes through (orders only inside the command) ----------------------------------------

        // Whether the player's post holds `node` (his post or under it). Every node in Theatre Commander, or in Career before a post is given.
        public static bool CommandsNode(CampaignState state, CommandNode node) =>
            node != null && (!On(state) || state.Command == null || !state.Command.HasPost || state.Command.Inside(node));

        // Whether the player may order `mover`: one of his side's (Theatre Commander: always), in Career only inside his post: a task force by its
        // node; a convoy by the sector it sails in (CommandsConvoy); a flight by its carrier's task force, else its squadron's base.
        public static bool Commands(CampaignState state, Mover mover)
        {
            if (mover == null || state == null || !state.IsPlayerSide(mover.SideId))
                return false;
            if (!On(state) || state.Command == null || !state.Command.HasPost)
                return true;
            CommandTree tree = state.Command;
            switch (mover)
            {
                case TaskForce group when group.Convoy != null:
                    return CommandsConvoy(state, group);
                case TaskForce group:
                    return tree.NodeOf(group.Id) is CommandNode node && tree.Inside(node);
                case Flight flight when flight.CarrierHullId != 0:
                    return state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == flight.CarrierHullId)) is TaskForce carrier && Commands(state, carrier);
                case Flight flight:
                    return state.Squadron(flight.SquadronId) is Squadron squadron ? CommandsSquadron(state, squadron)
                        // ((1.0.3, A6) Off a carrier's deck for good (Flight.LeftHullId, no squadron yet: a deck rebase, or a course onto
                        // a field): his by the group she sails in, else by where it is bound (Rebases.Plot sets no LandingBaseId).)
                        : flight.LeftHullId != 0 ? GroupOfHull(state, flight.LeftHullId) is TaskForce left && Commands(state, left)
                                                   || flight.Rebase?.ToId != null && CommandsBase(state, flight.Rebase.ToId)
                                                   || flight.Rebase != null && flight.Rebase.ToHullId != 0 && GroupOfHull(state, flight.Rebase.ToHullId) is TaskForce to && Commands(state, to)
                                                   || flight.LandingBaseId != null && CommandsBase(state, flight.LandingBaseId)
                        : flight.LandingBaseId != null && CommandsBase(state, flight.LandingBaseId);
                default:
                    return false;
            }
        }

        // A base of the player's side (Theatre Commander), in Career one his post holds (its node inside it).
        public static bool CommandsBase(CampaignState state, string baseId)
        {
            if (baseId == null || state == null || !state.IsPlayerSide(state.OwnerOf(baseId)))
                return false;
            if (!On(state) || state.Command == null || !state.Command.HasPost)
                return true;
            return state.Command.NodeOfBase(baseId) is CommandNode node && state.Command.Inside(node);
        }

        // A squadron by the base it is at. ((1.0.3, A6: fly home only) One of his away at a field outside his post
        // (Away) is that field's command too: only Fly home is his (Rebases.FlyHome), as package 7's ledger rule.)
        public static bool CommandsSquadron(CampaignState state, Squadron squadron) =>
            squadron != null && state.IsPlayerSide(squadron.SideId) && (!On(state) || state.Command == null || !state.Command.HasPost || CommandsBase(state, squadron.BaseId));

        // ((1.0.3, A6: aircraft rebased or landed at another airbase were "outside your command", and
        // were flown there; fly home only) In Career with a post, aircraft of his command at a field outside his
        // post: a detachment (Squadron.ParentId, up its parents) of a squadron whose field his post holds, a carrier's wing ashore
        // (Squadron.DetachedFromHullId) or aircraft off her deck (Squadron.LeftHullId) of a group he commands. That field's command, his to
        // order home only (Rebases.FlyHome, the Fleet panel's Your command: AWAY, "outside your command"), but never that field's own: kept out
        // of its squadrons (AirOperations.Land, SquadronRule.Pooled), given nothing by deliveries, never flown by its commander
        // (AI/BaseCommand.ViewOf). False at a field of his (his by its field) and outside Career.
        public static bool Away(CampaignState state, Squadron squadron) =>
            squadron != null && On(state) && state.Command != null && state.Command.HasPost && state.IsPlayerSide(squadron.SideId)
            && !CommandsBase(state, squadron.BaseId) && HisAway(state, squadron);

        private static bool HisAway(CampaignState state, Squadron squadron)
        {
            if (squadron.DetachedFromHullId != 0 || squadron.LeftHullId != 0)
                return GroupOfHull(state, squadron.DetachedFromHullId != 0 ? squadron.DetachedFromHullId : squadron.LeftHullId) is TaskForce carrier && Commands(state, carrier);
            Squadron up = squadron;
            for (int guard = 0; up != null && up.ParentId != 0 && guard < 8; guard++)
            {
                up = state.Squadron(up.ParentId);
                if (up != null && up.SideId == squadron.SideId && CommandsBase(state, up.BaseId))
                    return true;
            }
            return false;
        }

        // ((1.0.3, A6) Whether a squadron of `origin`'s landing at `fieldId` is kept apart from that field's own (AirOperations.Land: no pooling
        // into its type's squadron there, the squadron not moved there whole): his squadron (at his field, or away), the field outside his post.)
        public static bool KeepsApart(CampaignState state, Squadron origin, string fieldId) =>
            origin != null && On(state) && state.Command != null && state.Command.HasPost && !CommandsBase(state, fieldId)
            && (CommandsSquadron(state, origin) || HisAway(state, origin));

        // ((1.0.3, A6) The same for aircraft off a carrier's deck for good (Flight.LeftHullId) landing at `fieldId`: her group his.)
        public static bool KeepsApartOffDeck(CampaignState state, int hullId, string fieldId) =>
            hullId != 0 && On(state) && state.Command != null && state.Command.HasPost && !CommandsBase(state, fieldId)
            && GroupOfHull(state, hullId) is TaskForce carrier && Commands(state, carrier);

        private static TaskForce GroupOfHull(CampaignState state, int hullId) =>
            hullId == 0 ? null : state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == hullId));

        // (Section 5's table: "Rear Admiral: convoys and logistics in the sector") A convoy of ours: in Career, the Theatre's post always, a fleet's
        // or sector's while it sails in (or lies in a port of) one of its sectors; never below.
        public static bool CommandsConvoy(CampaignState state, TaskForce convoy)
        {
            if (!On(state) || state.Command == null || !state.Command.HasPost)
                return true;
            CommandNode post = state.Command.PlayerNode;
            if (post == null || post.Level is not (CommandLevel.Theatre or CommandLevel.Fleet or CommandLevel.Sector))
                return false;
            if (post.Level == CommandLevel.Theatre)
                return true;
            return state.Command.HomeSector(state, convoy) is CommandNode sector && state.Command.Inside(sector);
        }

        // --- Reorganising, in Career ----------------------------------------------------------------------------------------------

        // (The conservative choice: a Captain commands one task force) A task force the player may split, or form new groups from in port: not his
        // post itself when it is a task force (the new group would fall outside his command, under its sector's commander).
        public static bool MaySplit(CampaignState state, TaskForce group) => SplitRefused(state, group) == null;

        // Why the player may not split `group` or form a new group from its ships (null: he may): outside his command (whose it is); a Captain's
        // own task force; ((Rework M1b, carried from M1a) a task force of his task-group post when it already has TaskGroupMost task
        // forces: the new one would go to the sector (CommandTree.ParentForNew), out of his command.)
        public static string SplitRefused(CampaignState state, TaskForce group)
        {
            if (!Commands(state, group))
                return OutsideText(state, group) ?? "Not one of ours.";
            if (!(PlayerNode(state) is CommandNode post))
                return null;
            if (post.Level == CommandLevel.TaskForce && post.MoverId == group.Id)
                return "As a Captain you command this one task force: it can't be split, nor a new one formed from it (a task group comes with promotion).";
            CommandTree tree = state.Command;
            if (post.Level == CommandLevel.TaskGroup && tree.NodeOf(group.Id) is CommandNode node && tree.Superior(node) == post
                && tree.Children(post).Count(n => n.Level == CommandLevel.TaskForce) >= TaskGroupMost)
                return $"{post.Commander} has {TaskGroupMost} task forces already, the most a task group has: a new one would leave your command. Merge two first.";
            return null;
        }

        // ((Rework M1a) A task force formed in port from ships of the player's command (the base screen's New task force): in Career put where its
        // ships came from (its first source's superior: his sector, his task group), not where its port's sector would take it, so that it stays
        // in his command (CommandTree.Inherit does the same for a split at sea).)
        public static void Adopt(CampaignState state, TaskForce formed, TaskForce from)
        {
            CommandTree tree = state?.Command;
            if (!On(state) || tree == null || !tree.HasPost || formed == null || from == null)
                return;
            tree.Sync(state);
            CommandNode node = tree.NodeOf(formed.Id), source = tree.NodeOf(from.Id);
            if (node == null || source == null || tree.Inside(node) || !tree.Inside(source) || source.Id == tree.PlayerNodeId)
                return;
            int parent = tree.ParentForNew(source);
            node.ParentId = parent == 0 ? tree.Root.Id : parent;
            tree.Sync(state);
        }

        // A merge or a move of ships between two of the player's side's groups: both his (Theatre Commander: always), so that no ship of his
        // passes to another commander's group nor one of theirs to his.
        public static bool MayExchange(CampaignState state, TaskForce from, TaskForce to) => Commands(state, from) && Commands(state, to);

        // Whether the player's post assigns task forces to sectors: Theatre Commander, or in Career a fleet's or the theatre's post.
        public static bool PostAssigns(CampaignState state) =>
            !On(state) || state.Command == null || !state.Command.HasPost || state.Command.PlayerNode?.Level is CommandLevel.Theatre or CommandLevel.Fleet;

        // ((Rework F3) The player assigning a task force to a sector, or to the Theatre (`sectorId` null)): in Career both the group and where it
        // goes inside his post, and his post a fleet or the Theatre (only those assign task forces).
        public static string AssignRefused(CampaignState state, int moverId, string sectorId)
        {
            if (!On(state) || state.Command == null || !state.Command.HasPost)
                return null;
            CommandTree tree = state.Command;
            if (!PostAssigns(state))
                return "Only a fleet's or the theatre's commander assigns task forces to sectors.";
            if (!(tree.NodeOf(moverId) is CommandNode node) || !tree.Inside(node))
                return OutsideText(state, state.TaskForces.FirstOrDefault(t => t.Id == moverId));
            CommandNode target = sectorId == null ? tree.Root : tree.SectorNode(sectorId);
            return target != null && tree.Inside(target) ? null : $"{target?.Commander ?? "That sector"} is outside your command.";
        }

        // --- Procurement (the side's AI buys ships and aircraft below Vice Admiral, the shipyard hidden there) -----------------

        // ((Rework G6: only the theatre commander can buy and anything lower can ask, so a fleet commander cannot buy a ship for another
        // fleet commander, nor for a superior) Whether he buys at the shipyard: Theatre Commander, or the theatre's post.
        public static bool MayBuy(CampaignState state) => !On(state) || PlayerNode(state)?.Level == CommandLevel.Theatre;

        // ((The +80 was the side's income, not the task force's; in Career the income is what is under the player's command, plus battle
        // income) The points a Career player has are his command's, not his side's: the daily income of the bases his post holds (Economy: a
        // task force's or a task group's post holds none), and what a battle or a strike pays only when a unit of his command was in it (Earns);
        // his orders pay as before. Theatre Commander, another side, and a Career before its post is given: the side's, as ever.
        public static bool OwnPoints(CampaignState state, string sideId) =>
            On(state) && state.IsPlayerSide(sideId) && state.Command != null && state.Command.HasPost;

        public static bool Earns(CampaignState state, string sideId, BattlePlan plan) =>
            !OwnPoints(state, sideId) || plan == null || plan.Units.Any(u => u.SideId == sideId && Awards.His(state, u));

        // Whether he asks instead (Admiralty.Ask): in Career below the theatre's post.
        public static bool Asks(CampaignState state) => !MayBuy(state);

        // Why the player may not order at the shipyard now (null: he may): in Career below Vice Admiral.
        public static string ShipyardRefused(CampaignState state)
        {
            if (MayBuy(state))
                return null;
            return "Only the theatre commander buys ships and aircraft: ask your superior for what you need.";
        }

        // (Section 5's table: procurement and the side's planning belong to the fleet level) A side-wide purchase (merchant tonnage, an airlift
        // flight): in Career a fleet's or the theatre's post only. Null when allowed, else why not.
        public static string SideWideRefused(CampaignState state)
        {
            if (!On(state) || state.Command == null || !state.Command.HasPost)
                return null;
            // ((Rework G6) The theatre commander's alone, as every purchase.)
            return state.Command.PlayerNode?.Level == CommandLevel.Theatre ? null : "Bought by the theatre commander.";
        }

        // --- What the player is told --------------------------------------------------------------------------------------------

        // (The MISSION panel's line for his post's standing orders (AI/RegionCommand.StandingOrders): "Orders from RADM Kato (Sea of
        // Japan): guard Sasebo. Carry them out as you see fit." Null outside Career, for a post that gets none (a sector and above), or with no
        // sector over it run by its commander.)
        // ((Rework G4: the sector's standing order stays on MISSION as free guidance only while no order stands) An Admiralty order of
        // his under way, his post's own, comes first: "Orders from RADM Kato (Sea of Japan): intercept ..., due 14:00 tomorrow." `orders` false:
        // the sector's guidance alone, for its own notice (AI/RegionCommand.Standing).)
        public static string StandingText(CampaignState state, CommandNode post, bool orders = true)
        {
            CommandTree tree = state?.Command;
            if (!On(state) || tree == null || post == null)
                return null;
            if (orders && post.Id == tree.PlayerNodeId && state.AdmiraltyOrders.Where(o => state.IsPlayerSide(o.SideId) && o.Status == OrderStatus.Active && o.Kind != OrderKind.Rescue && o.Kind != OrderKind.CableTap)
                    .OrderBy(o => o.Deadline).ThenBy(o => o.Id).FirstOrDefault() is AdmiraltyOrder order)
                return $"Orders from {SuperiorName(state)}: {order.Title}, due {TimeText.At(order.Deadline, state.Now)}.";
            if (post.StandingFrom == 0 || !(tree.Node(post.StandingFrom) is CommandNode from))
                return null;
            string who = Commanders.PersonOf(state, from) is CommanderPerson person ? $"{Commanders.Title(state, person)} ({from.Commander})" : from.Commander;
            return post.StandingWhat != null
                ? $"Orders from {who}: {post.StandingWhat}. Carry them out as you see fit."
                : $"Orders from {who}: none at present. Act as you see fit.";
        }

        // --- (Rework G4: signed by the direct superior) Who gives him his orders -----------------------------------------

        // The node above his post that orders him: a task force's, a task group's or an air base's sector (none: its fleet), a sector's fleet;
        // null for a fleet or the theatre (the side's headquarters and its naval command, no one person), outside Career or with no post.
        public static CommandNode SuperiorNode(CampaignState state)
        {
            CommandNode post = PlayerNode(state);
            CommandTree tree = state?.Command;
            if (post == null || tree == null)
                return null;
            return post.Level switch
            {
                CommandLevel.TaskForce or CommandLevel.TaskGroup or CommandLevel.Base => tree.SectorOf(post) ?? tree.FleetOf(post),
                CommandLevel.Sector => tree.FleetOf(post),
                _ => null,
            };
        }

        // His superior as his orders name him: "RADM Kato (Sea of Japan)" (the node's name when no person holds it); the side's headquarters for
        // a fleet ("CINCPACFLT"), its naval command for the theatre ("CNO Washington DC"). Null outside Career or with no post.
        public static string SuperiorName(CampaignState state)
        {
            CommandNode post = PlayerNode(state);
            if (post == null)
                return null;
            if (SuperiorNode(state) is CommandNode from)
                return Commanders.PersonOf(state, from) is CommanderPerson person ? $"{Commanders.Title(state, person)} ({from.Commander})" : from.Commander;
            SideDefinition side = state.Definition.Side(state.PlayerSideId);
            string hq = string.IsNullOrWhiteSpace(side?.hq) ? null : side.hq, command = string.IsNullOrWhiteSpace(side?.command) ? null : side.command;
            return (post.Level == CommandLevel.Theatre ? command ?? hq : hq ?? command) ?? "the Admiralty";
        }

        // An order's paper heading in Career: from his superior (SuperiorName), to him at his post ("CAPT J. Reed, TF Kidd"); null outside Career
        // or with no post (the side's naval command to its headquarters, as in Theatre Commander: OrderBriefing.Header).
        // (A person's heading as a naval message gives his office: "RADM Kato, Commander Sea of Japan
        // sector".)
        public static (string From, string To)? OrderHeading(CampaignState state)
        {
            CommandNode post = PlayerNode(state);
            if (post == null)
                return null;
            string to = post.Level == CommandLevel.Theatre ? PlayerCommander.Title(state) : $"{PlayerCommander.Title(state)}, {post.Commander}";
            string from = SuperiorNode(state) is CommandNode node && Commanders.PersonOf(state, node) is CommanderPerson person
                ? $"{Commanders.Title(state, person)}, Commander {node.Commander}{(node.Level == CommandLevel.Sector ? " sector" : "")}"
                : SuperiorName(state);
            // (A naval message's heading carries no full stops, as HQ's career papers: "CAPT", not "CAPT.": CareerOrders.)
            return (from?.Replace(".", ""), to?.Replace(".", ""));
        }

        // The line for a unit of his command (his post's, or a task force under it), or null.
        public static string StandingTextFor(CampaignState state, Mover mover)
        {
            CommandNode post = PlayerNode(state);
            if (post == null || !(mover is TaskForce group) || !Commands(state, group))
                return null;
            return StandingText(state, post);
        }

        // (Outside the command the player may open other units' and bases' panels read-only) The line a panel shows for a unit
        // outside the player's command: whose it is. Null for one he commands (or the enemy's).
        // ((Tutorial lessons, the lock in the UI: a locked click is refused with one line that
        // names the lesson that opens it and repeats the task, as Career refuses an order outside the player's command) While the lessons run,
        // one of ours they have not opened yet: the lesson's line (Lessons.RefusedUnit; `lesson`: the narrower key the asking site stands for,
        // "sortie:<id>", or "contact" for a site never locked). Every site that asks this refuses by itself. Commands is not touched: the AI and
        // the awards read it.)
        public static string OutsideText(CampaignState state, Mover mover, string lesson = null)
        {
            if (mover == null || !state.IsPlayerSide(mover.SideId))
                return null;
            if (Lessons.RefusedUnit(state, mover, lesson) is string locked)
                return locked;
            if (Commands(state, mover))
                return null;
            CommandNode node = NodeOfUnit(state, mover);
            // ((Rework M1b, carried from M1a: an outside flight's line names its base rather than the sector) A flight: the base (or
            // carrier group) it flies from, and that command's commander.)
            if (mover is Flight && node != null)
                return $"Outside your command: {mover.Name} flies from {node.Commander}{CommanderOf(state, node)}. You can look, not give orders.";
            return $"Outside your command: {mover.Name} is under {Under(state, node)}. You can look, not give orders.";
        }

        // ((Tutorial lessons, the lock in the UI) The UI's "may this unit be given an order now": in his command (Commands, untouched) and opened
        // by the lessons (Lessons.AllowsMover; always, with none running). For the UI's sites that asked Commands alone (the orders lists, the
        // waypoint drags, the panels' RTB and Land at); the AI keeps Commands.
        public static bool MayOrder(CampaignState state, Mover mover) => Commands(state, mover) && Lessons.AllowsMover(state, mover);

        // The same at a base: his, and its orders opened ("base.orders:<id>").
        public static bool MayOrderBase(CampaignState state, string baseId) => CommandsBase(state, baseId) && Lessons.RefusedBase(state, baseId) == null;

        // (A flight by its carrier's task force, else its squadron's base.)
        private static CommandNode NodeOfUnit(CampaignState state, Mover mover)
        {
            CommandTree tree = state.Command;
            return mover switch
            {
                TaskForce group => tree?.NodeOf(group.Id),
                Flight flight when flight.CarrierHullId != 0 => state.TaskForces.FirstOrDefault(t => t.Ships.Any(h => h.Id == flight.CarrierHullId)) is TaskForce carrier
                    ? tree?.NodeOf(carrier.Id) : null,
                Flight flight => tree?.NodeOfBase(state.Squadron(flight.SquadronId)?.BaseId ?? flight.LandingBaseId),
                _ => null,
            };
        }

        // (The flight panel's header) Whose a flight is: its fleet ("7th Fleet"), else its sector, else the command it flies from; null with none.
        public static string FliesFor(CampaignState state, Flight flight)
        {
            CommandNode node = NodeOfUnit(state, flight);
            if (node == null)
                return null;
            return (state.Command.FleetOf(node) ?? state.Command.SectorOf(node) ?? node).Commander;
        }

        // ((Tutorial lessons, as OutsideText) A base of ours whose orders the lessons have not opened: the lesson's line (Lessons.RefusedBase;
        // `lesson`: "airops:<id>" for that field's AIR OPS).)
        public static string OutsideBaseText(CampaignState state, string baseId, string lesson = null)
        {
            if (baseId == null || !state.IsPlayerSide(state.OwnerOf(baseId)))
                return null;
            if (Lessons.RefusedBase(state, baseId, lesson) is string locked)
                return locked;
            if (CommandsBase(state, baseId))
                return null;
            return $"Outside your command: {state.Base(baseId)?.name ?? baseId} is under {Under(state, state.Command?.NodeOfBase(baseId))}. You can look, not give orders.";
        }

        // ((1.0.3, A6) Whether a base of ours concerns him: his post holds it, or units of his command lie there (a task force of his docked in
        // it, aircraft of his away at it: Away). A raid or missiles on it are told to him as at his own bases (BaseStrikes), not as "outside
        // your command" while his flotilla lies there.)
        public static bool HisAt(CampaignState state, string baseId) =>
            CommandsBase(state, baseId)
            || baseId != null && state != null && On(state) && state.Command != null && state.Command.HasPost && state.IsPlayerSide(state.OwnerOf(baseId))
               && (state.TaskForces.Any(t => t.PortId == baseId && t.Ships.Count > 0 && Commands(state, t))
                   || state.Squadrons.Any(s => s.BaseId == baseId && s.Airframes.Count > 0 && Away(state, s)));

        // Who runs a node outside the player's post: its sector's commander, else its fleet's, else the theatre's commanders. (Player-facing
        // text: "sector", never "region".)
        private static string Under(CampaignState state, CommandNode node)
        {
            CommandTree tree = state.Command;
            CommandNode above = tree == null || node == null ? null : tree.SectorOf(node) ?? tree.FleetOf(node);
            if (above == null)
                return "the theatre's commanders";
            return $"{above.Commander}{CommanderOf(state, above)}";
        }

        // " (RADM Kato)", or "" for a node without a named commander.
        private static string CommanderOf(CampaignState state, CommandNode node) =>
            Commanders.PersonOf(state, node) is CommanderPerson person ? $" ({Commanders.Title(state, person)})" : "";
    }
}
