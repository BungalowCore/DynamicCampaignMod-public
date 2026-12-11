using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework G9-5) Handing an operation down: the player's own
    // operation under way, any type, carried out by a fleet under him (Theatre Commander, the theatre post) or a sector under him (a fleet post).
    //
    // It stays a normal operation in the Admiralty's lists (AdmiraltyOperation.HandedTo says who sails): the hold hours, events, papers, points and Career promotion points run as
    // for one he carries out himself, so "he stays answerable" costs no code of its own. Taken back is free and at once, and the operation goes on from the phase under way, its
    // deadline unchanged. In Theatre Commander a handed take-a-port is how an AI landing happens: "his order, not theirs".
    //
    // The active phase becomes jobs of a sector (AI/RegionCommand: AddOperationJobs, CommandLandings, CommandHandedStrikes): a fleet holds it, its sector does the work (the fleet's
    // sector nearest it when it lies outside them); a sector holder uses its own groups.
    internal enum HandDownMark
    {
        None,
        // Too little of his can be there: the planner's amber triangle.
        Thin,
        // Nothing of his can: the planner's red mark.
        Nothing,
    }

    // A commander in the picker: who he is, the phase as his staff reads it, and why he can't take it (null: he can).
    internal sealed class HandDownChoice
    {
        public CommandNode Node;
        public CommanderPerson Person;
        public string Who, Post, Base, Stance, Estimate, Greyed;
        public int InTime, TaskForces;
        public HandDownMark Mark;
    }

    internal sealed partial class Admiralty
    {
        // ((Rework G9-5) A handed phase's sector jobs: their own key prefix, so that an "op:" job's rules still hold.)
        public const string HandedJob = "hand:";
        // (Nobody on it this long: he is told once, "never have an order sit with nobody on it and no word".)
        public const double HandedShortHours = 6;
        // ((1.0.5, C1) Operation.HandedAnswer: the field's own default, never handed down or (handed down) from a save before C1 (HandedFromOlderSave); taken back (0);
        // he takes it with no group named yet; a group named; he refuses it at the end of the commanders' next round (no group is given it meanwhile); he has
        // said he takes it though no group can go yet.)
        public const int HandedOlderSave = -1, HandedWillTake = 1, HandedNamed = 2, HandedRefuses = 3, HandedWaiting = 4;

        // ((1.0.5, C1) A plain no is coming: none of the commander's groups is sent for it (AI/RegionCommand, its landings and strikes).)
        internal static bool Refusing(AdmiraltyOperation operation) => operation.HandedAnswer == HandedRefuses;

        // --- What the commanders' round reads ----------------------------------------------------------------------------------

        // An operation's phase under way; null with none.
        internal static AdmiraltyOrder PhaseUnderWay(CampaignState state, AdmiraltyOperation operation)
        {
            foreach (AdmiraltyOrder order in state.AdmiraltyOrders)
                if (order.OperationId == operation.Id && order.Status == OrderStatus.Active)
                    return order;
            return null;
        }

        internal static string HandedPrefix(AdmiraltyOperation operation, AdmiraltyOrder phase) => $"{HandedJob}{operation.Id}:{phase.Phase}";

        // The sector that does the work: a sector holder's own; a fleet's sector over the phase, else its sector nearest it, one its commander runs.
        internal static CommandNode HandedRegion(CampaignState state, CommandTree tree, AdmiraltyOperation operation, AdmiraltyOrder phase)
        {
            CommandNode holder = tree.Node(operation.HandedTo);
            if (holder == null || holder.Level == CommandLevel.Sector)
                return holder;
            CommandNode at = tree.SectorAt(state, phase.Area);
            if (at != null && tree.Superior(at) == holder && tree.Automatic(at))
                return at;
            SectorMap map = state.Sectors;
            return tree.SectorsOf(holder).Where(tree.Automatic).Where(r => map.Index(r.SectorId) >= 0)
                .OrderBy(r => GeoPoint.DistanceNm(map.Labels[map.Index(r.SectorId)], phase.Area)).ThenBy(r => r.Id).FirstOrDefault();
        }

        // A job's phase still running, in the hands of the commander whose job it is: Take back, the phase's end and Call off all make it false.
        internal static bool HandedRuns(CampaignState state, string job)
        {
            foreach (AdmiraltyOperation operation in state.Operations)
                if (operation.HandedTo != 0 && operation.Status == OrderStatus.Active && PhaseUnderWay(state, operation) is AdmiraltyOrder phase
                    && job.StartsWith(HandedPrefix(operation, phase) + ":"))
                    return true;
            return false;
        }

        // Whether a fleet or sector holds an operation handed down.
        internal bool HoldsHanded(int nodeId) => _state.Operations.Any(o => o.HandedTo == nodeId && o.Status == OrderStatus.Active);

        // --- Who can take it ----------------------------------------------------------------------------------------------------

        // The commanders his post hands down to: Theatre Commander and the theatre post a fleet, a fleet post a sector; nobody at any other.
        private IEnumerable<CommandNode> HandDownTo(CommandTree tree)
        {
            if (tree == null || !tree.SectorsBuilt || _state.Sectors == null)
                return Enumerable.Empty<CommandNode>();
            if (!InCareer)
                return tree.Fleets;
            CommandNode post = CareerPost;
            return post?.Level == CommandLevel.Theatre ? tree.Fleets : post?.Level == CommandLevel.Fleet ? tree.SectorsOf(post) : Enumerable.Empty<CommandNode>();
        }

        // Whether HAND TO COMMANDER is on the card: under way, his own, not handed down already, and someone under him.
        // ((Rework G10) Never a Front support: its air phase is a squadron he puts on the front himself in AIR OPS, and no commander's round can do that for him.)
        // ((Rework G8) Nor a SEAL insertion: its battle is played by him, never auto-resolved, and a commander's round could only auto-resolve it.)
        public bool CanHandDown(AdmiraltyOperation operation) =>
            operation != null && operation.Status == OrderStatus.Active && _state.IsPlayerSide(operation.SideId) && operation.HandedTo == 0 && operation.Template != OperationTemplate.FrontSupport
            && operation.Template != OperationTemplate.SealInsertion && HandDownTo(_state.Command).Any();

        // Why a commander can't take it now (null: he can): under his direct control; already running his own or holding another handed down, until it ends.
        private string HandDownGreyed(CommandTree tree, AdmiraltyOperation operation, CommandNode node)
        {
            if (!tree.Automatic(node))
                return "Under your direct control";
            if (tree.Held.FirstOrDefault(h => h.HolderId == node.Id) is HeldOperation own)
                return $"Running Operation {own.Operation.Name} until it ends";
            return _state.Operations.FirstOrDefault(o => o != operation && o.HandedTo == node.Id && o.Status == OrderStatus.Active) is AdmiraltyOperation other
                ? $"Carrying out Operation {other.Name} until it ends" : null;
        }

        // The picker's lines: those who can take it first, the most in time first, those greyed last. Built when it opens and as its signature changes, never per frame.
        public List<HandDownChoice> HandDownChoices(AdmiraltyOperation operation)
        {
            CommandTree tree = _state.Command;
            AdmiraltyOrder phase = operation == null ? null : PhaseUnderWay(_state, operation);
            if (phase == null)
                return new List<HandDownChoice>();
            return HandDownTo(tree).Select(n => Choice(tree, operation, phase, n))
                .OrderBy(c => c.Greyed != null).ThenByDescending(c => c.InTime).ThenBy(c => c.Node.Id).ToList();
        }

        private HandDownChoice Choice(CommandTree tree, AdmiraltyOperation operation, AdmiraltyOrder phase, CommandNode node)
        {
            var choice = new HandDownChoice
            {
                Node = node,
                Person = Commanders.PersonOf(_state, node),
                Who = Commanders.Who(_state, node),
                Post = node.Commander,
                Base = BaseOfPost(node)?.name,
                Stance = CommandRules.Describe(CommanderTraits.StanceOf(_state, node)),
                Greyed = HandDownGreyed(tree, operation, node),
            };
            if (choice.Greyed != null)
                return choice;
            List<TaskForce> groups = GroupsRunBy(tree, node);
            choice.TaskForces = groups.Count;
            List<TaskForce> inTime = groups.Where(t => TakesUp(t, phase) && InTimeFor(t, phase)).ToList();
            choice.InTime = inTime.Count;
            Read(tree, phase, node, inTime, choice);
            return choice;
        }

        // A fleet's base (the supply chain's hub), a sector's largest port.
        public BaseDefinition BaseOfPost(CommandNode node)
        {
            string side = _state.PlayerSideId;
            if (node.Level == CommandLevel.Fleet)
                return SupplyChain.HubOf(_state, side, _state.Definition.Fleet(node.FleetId));
            return _state.Definition.bases.Where(b => b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == side && _state.Sectors.SectorAt(_state.Position(b)) == node.SectorId)
                .OrderByDescending(b => b.Weight).ThenBy(b => b.id, StringComparer.Ordinal).FirstOrDefault();
        }

        // The task forces his command can send, as RegionCommand.Run sees them: under sectors its commander runs, on Automatic, afloat, not convoys.
        private List<TaskForce> GroupsRunBy(CommandTree tree, CommandNode node) =>
            (node.Level == CommandLevel.Sector ? new[] { node } : tree.SectorsOf(node).Where(tree.Automatic))
            .SelectMany(tree.Children).Where(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n))
            .Select(n => _state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)).Where(t => t != null && t.Ships.Count > 0 && t.Convoy == null).ToList();

        // A group of the kind that can carry this phase out, as the sector's own choice reads (Commander.FitsHanded).
        private bool TakesUp(TaskForce t, AdmiraltyOrder phase)
        {
            switch (phase.Kind)
            {
                case OrderKind.CapturePort:
                    return Landings != null && _state.Base(phase.BaseId) is BaseDefinition port && Landings.Battalions(t) >= GarrisonOf(_state, port);
                case OrderKind.LandBeach:
                    return Landings != null && Landings.Battalions(t) > 0;
                case OrderKind.LandStrike:
                    return Strikes != null && Strikes.LandAttackLoad(t).Count > 0;
                case OrderKind.CableTap:
                    return t.Ships.Any(TapBoat);
            }
            if (Landings != null && t.Ships.Any(s => Landings.LiftOf(s) > 0))
                return false;
            return !(HoldsArea(phase) || phase.Kind == OrderKind.CoverConvoy) || Warships(t) && HandedWorth(t, phase) > 0;
        }

        // The ships of a group that count for holding this phase.
        private int HandedWorth(TaskForce t, AdmiraltyOrder phase) => t.Ships.Count(s => HoldingWarship(s) && (phase.Kind != OrderKind.ClearRoute || Asw(s)));

        private bool InTimeFor(TaskForce t, AdmiraltyOrder phase)
        {
            if (phase.Kind == OrderKind.LandStrike && Strikes != null && Strikes.LoadInReach(t, phase.Area).Count > 0)
                return true;
            GeoPoint at = phase.Kind == OrderKind.CoverConvoy && _state.TaskForces.FirstOrDefault(c => c.Id == phase.TargetId) is TaskForce convoy ? convoy.Position : phase.Area;
            double left = Math.Max(0, (phase.Deadline - _state.Now).TotalHours),
                held = HoldsArea(phase) ? Math.Max(0, phase.Required - phase.Progress) : phase.Kind == OrderKind.CoverConvoy ? EscortNeededHours : 0;
            return Arrives(t, at, Math.Max(1, left - held)) || GeoPoint.DistanceNm(t.Position, at) <= phase.AreaNm;
        }

        // What the phase is called in the staff's line.
        private static string PhaseWord(AdmiraltyOrder phase) => phase.Kind switch
        {
            OrderKind.Barrier => "barrier",
            OrderKind.Blockade => "blockade",
            OrderKind.PrepareBeach => "beach",
            OrderKind.ClearRoute => "sweep",
            OrderKind.DefendBase => "defence",
            OrderKind.CableTap => "tap",
            _ => "phase",
        };

        // The staff's one line, and its mark: advice, as the planner's are.
        private void Read(CommandTree tree, AdmiraltyOrder phase, CommandNode node, List<TaskForce> inTime, HandDownChoice choice)
        {
            string battalions = phase.Kind == OrderKind.CapturePort && _state.Base(phase.BaseId) is BaseDefinition port ? $"with {GarrisonOf(_state, port)} battalions " : "";
            if (inTime.Count == 0)
            {
                choice.Mark = HandDownMark.Nothing;
                choice.Estimate = phase.Kind switch
                {
                    OrderKind.CapturePort or OrderKind.LandBeach => $"No landing group of his {battalions}can be there before the deadline.",
                    OrderKind.LandStrike => "Nothing of his with land-attack missiles can reach it before the deadline.",
                    OrderKind.CableTap => "No submarine of his can be there before the deadline.",
                    _ => "Nothing of his can be there before the deadline.",
                };
                return;
            }
            CommandNode over = tree.SectorAt(_state, phase.Area);
            bool own = over != null && (over == node || tree.Superior(over) == node);
            string water = own ? $", and {over.Commander} is his own water." : ", though it lies outside his waters.";
            string groups = inTime.Count == 1 ? "One group" : $"{inTime.Count} groups";
            if (HoldsArea(phase) && phase.Kind != OrderKind.CableTap)
            {
                int ships = inTime.Sum(t => HandedWorth(t, phase)), need = HoldNeeded(phase);
                string word = phase.Kind == OrderKind.ClearRoute ? "anti-submarine ships" : "warships";
                if (ships < need)
                {
                    choice.Mark = HandDownMark.Thin;
                    choice.Estimate = $"{groups} can be there in time; the {PhaseWord(phase)} needs {need} {word}.";
                    return;
                }
                choice.Estimate = $"Enough {word} for the {PhaseWord(phase)}{water}";
                return;
            }
            choice.Estimate = phase.Kind switch
            {
                OrderKind.CapturePort or OrderKind.LandBeach => $"A landing group {battalions}can be there in time{water}",
                OrderKind.LandStrike => $"{groups} with land-attack missiles in reach in time{water}",
                OrderKind.CableTap => $"A boat can be there in time{water}",
                OrderKind.FleetAction => $"{groups} can reach the enemy in time{water}",
                _ => $"{groups} can be there in time{water}",
            };
        }

        // --- Handing down, taking back -------------------------------------------------------------------------------------------

        // Handed to that commander from the phase under way. Null when done; else why not.
        public string HandDown(AdmiraltyOperation operation, int nodeId)
        {
            if (!CanHandDown(operation) || PhaseUnderWay(_state, operation) == null)
                return "That operation can't be handed down now.";
            CommandTree tree = _state.Command;
            CommandNode node = HandDownTo(tree).FirstOrDefault(n => n.Id == nodeId);
            if (node == null)
                return "That commander is not under you.";
            if (HandDownGreyed(tree, operation, node) is string greyed)
                return greyed;
            operation.HandedTo = node.Id;
            operation.HandedAt = _state.Now;
            operation.HandedShortTold = 0;
            // ((1.0.5, C1) Nothing said of it yet: his answer at the end of the commanders' next round (HandedAnswers), the phases done before it his own.
            // Whether it is a plain no, decided now, before any group of his could be sent: the staff's own estimate, as the picker shows it
            // (Read: HandDownMark.Nothing); its words kept for his line (Operation.HandedKeptClear), and no group given it meanwhile (Refusing).)
            operation.HandedRoundSeen = false;
            operation.HandedSailedTold = 0;
            AdmiraltyOrder under = PhaseUnderWay(_state, operation);
            operation.HandedDoneTold = under.Phase - 1;
            HandDownChoice read = Choice(tree, operation, under, node);
            operation.HandedAnswer = read.Mark == HandDownMark.Nothing ? HandedRefuses : HandedWillTake;
            operation.HandedKeptClear = read.Mark == HandDownMark.Nothing ? read.Estimate : null;
            node.Report.Add($"Operation {operation.Name} handed down to it");
            _state.Tell(operation.SideId, $"Operation {operation.Name} handed down to {Commanders.Who(_state, node)}, {node.Commander}. You stay answerable for it.", MessageKind.Admiralty, MessageLevel.Routine);
            return null;
        }

        // Taken back, free: he carries on from the phase under way, its deadline unchanged, its groups back to their sector's work at once. Null when done; else why not.
        public string TakeBack(AdmiraltyOperation operation)
        {
            if (operation == null || operation.Status != OrderStatus.Active || operation.HandedTo == 0)
                return "That operation is not in a commander's hands.";
            CommandTree tree = _state.Command;
            string who = Commanders.Who(_state, tree.Node(operation.HandedTo));
            Returned(tree, operation);
            _state.Tell(operation.SideId, $"Operation {operation.Name} taken back from {who}. It is yours to carry on from the phase under way.", MessageKind.Admiralty, MessageLevel.Routine);
            return null;
        }

        private void Returned(CommandTree tree, AdmiraltyOperation operation)
        {
            string prefix = $"{HandedJob}{operation.Id}:";
            CommandNode holder = tree.Node(operation.HandedTo);
            foreach (CommandNode node in tree.Nodes.Where(n => n.Job?.StartsWith(prefix) == true).ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId);
                // (A landing already unloading goes on: stopping it would lose the hours done. It is his own mission now, not the sector's job.)
                if (group?.Mission?.HoldSince != null)
                {
                    node.TaskedBy = 0;
                    node.Job = null;
                    continue;
                }
                tree.Release(_state, node, group);
                node.Doing = "awaiting its next order";
            }
            foreach (AdmiraltyOrder phase in PhasesOf(operation))
                phase.LandingGroupId = 0;
            if (holder != null)
                holder.Doing = null;
            operation.HandedTo = 0;
            operation.HandedAt = default;
            operation.HandedStruckAt = default;
            operation.HandedShortTold = 0;
            operation.HandedRoundSeen = false;
            operation.HandedAnswer = operation.HandedSailedTold = operation.HandedDoneTold = 0;
            operation.HandedKeptClear = null;
        }

        // --- Its round -----------------------------------------------------------------------------------------------------------

        // Every HeldRoundMinutes: a commander no longer under him, or put under his direct control, gives it back (said); a fleet action's area follows the enemy as the side
        // knows him; a phase with nobody on it long enough is said, once.
        private void HandedRound(CommandTree tree)
        {
            foreach (AdmiraltyOperation operation in _state.Operations)
            {
                if (operation.HandedTo == 0)
                    continue;
                CommandNode holder = tree.Node(operation.HandedTo);
                // (Ended: his line and his sitrep say so, and he is free for the next.)
                if (operation.Status != OrderStatus.Active)
                {
                    if (holder != null)
                    {
                        holder.Doing = null;
                        holder.Report.Add($"Operation {operation.Name}, handed down to it, {(operation.Status == OrderStatus.Completed ? "accomplished" : operation.Status == OrderStatus.Failed ? "failed" : "called off")}");
                        // ((1.0.5, C1: one at the end) His own line, beside the Admiralty's with its points; said once (HandedTo cleared, and saved so).
                        // Called off or withdrawn: his own act, or the Admiralty's line says why.)
                        if (operation.Status == OrderStatus.Completed || operation.Status == OrderStatus.Failed)
                            _state.Tell(operation.SideId, $"{holder.Commander}: Operation {operation.Name} {(operation.Status == OrderStatus.Completed ? "accomplished" : "failed")}.",
                                MessageKind.Admiralty, MessageLevel.Routine);
                        // ((1.0.5, C2) Accomplished: a success of his commander's, told by this line alone: recorded for the Situation tab.)
                        if (operation.Status == OrderStatus.Completed && AlliedSuccesses.HolderOf(tree, holder) is (var fleet, var sector) && fleet != null)
                            AlliedSuccesses.Record(_state, fleet, sector, SuccessKind.Operation, $"Operation {operation.Name} accomplished.",
                                PhasesOf(operation).LastOrDefault()?.Area ?? default, toldElsewhere: true);
                    }
                    operation.HandedTo = 0;
                    continue;
                }
                if (holder == null || !tree.Automatic(holder) || !HandDownTo(tree).Contains(holder))
                {
                    // (A promotion from a fleet to the theatre leaves a sector under him, but no longer his to hand to.)
                    string why = holder == null ? "its commander is gone" : !tree.Automatic(holder) ? $"{holder.Commander} is under your direct control now"
                        : tree.Inside(holder) ? $"{holder.Commander} no longer reports to you directly" : "its commander is no longer under you";
                    Returned(tree, operation);
                    _state.Tell(operation.SideId, $"Operation {operation.Name} is yours again: {why}.", MessageKind.Admiralty, MessageLevel.Notice);
                    continue;
                }
                if (!(PhaseUnderWay(_state, operation) is AdmiraltyOrder phase))
                    continue;
                if (phase.Kind == OrderKind.FleetAction)
                    FollowContact(phase);
                holder.Doing = $"Operation {operation.Name}, phase {phase.Phase} of {operation.Phases.Count}, handed down";
                HandedTold(tree, operation, phase, holder);
                if (operation.HandedShortTold != phase.Phase && !Manned(tree, operation, phase)
                    && (_state.Now - (phase.Issued > operation.HandedAt ? phase.Issued : operation.HandedAt)).TotalHours >= HandedShortHours)
                {
                    operation.HandedShortTold = phase.Phase;
                    // (A stop: he stays answerable, and would otherwise run to the deadline unawares.)
                    // ((1.0.5, A4: refused plainly) When the groups that could do it are capital groups kept clear of a danger,
                    // the true reason (Operation.HandedKeptClear, AI/AlliedCapital.HandedRefusal).)
                    string why = Bracketed(operation.HandedKeptClear);
                    _state.Tell(operation.SideId, $"{Commanders.Who(_state, holder)}, {holder.Commander}: no group of his is free for Operation {operation.Name}, phase {phase.Phase}{why}.", MessageKind.Admiralty, MessageLevel.Notice, phase.Area)
                        .Stops(FastForwardStop.CommanderNeedsOrders);
                }
            }
        }

        // A group of his is on the phase, or (a land strike) a strike for it has gone in since it began.
        private bool Manned(CommandTree tree, AdmiraltyOperation operation, AdmiraltyOrder phase)
        {
            string prefix = HandedPrefix(operation, phase) + ":";
            return tree.Nodes.Any(n => n.Job?.StartsWith(prefix) == true) || phase.Kind == OrderKind.LandStrike && operation.HandedStruckAt >= phase.Issued;
        }

        // ((1.0.5, C1: he answers at once) What its commander says of it, each line once (the marks on the operation, saved):
        // - the phases done since the last told: "7th Fleet North: Operation TRIDENT, phase 1 of 2 done: barrier off Okinawa.";
        // - the sailing of the phase's first group to put to sea: "7th Fleet North: DESRON 15 has sailed for Operation TRIDENT, phase 1." (not for a group already at
        //   sea when it was given the phase: marked told, nothing said).
        // His answer: HandedAnswers.
        private void HandedTold(CommandTree tree, AdmiraltyOperation operation, AdmiraltyOrder phase, CommandNode holder)
        {
            string side = operation.SideId;
            foreach (AdmiraltyOrder done in PhasesOf(operation).Where(p => p.Status == OrderStatus.Completed && p.Phase > operation.HandedDoneTold && p.Phase < phase.Phase).OrderBy(p => p.Phase).ToList())
            {
                operation.HandedDoneTold = done.Phase;
                string what = PhaseName(done);
                _state.Tell(side, $"{holder.Commander}: Operation {operation.Name}, phase {done.Phase} of {operation.Phases.Count} done{(what.Length > 0 ? $": {what}" : "")}.",
                    MessageKind.Admiralty, MessageLevel.Routine, done.Area);
                // ((1.0.5, C2) A success of his commander's, told by this line alone: recorded for the Situation tab.)
                if (AlliedSuccesses.HolderOf(tree, holder) is (var fleet, var sector) && fleet != null)
                    AlliedSuccesses.Record(_state, fleet, sector, SuccessKind.Phase, $"Operation {operation.Name}, phase {done.Phase} of {operation.Phases.Count} done{(what.Length > 0 ? $": {what}" : "")}.",
                        done.Area, toldElsewhere: true);
            }
            // (Not before his answer has named a group: that line comes first.)
            if (operation.HandedAnswer != HandedNamed || operation.HandedSailedTold == phase.Phase)
                return;
            if (OnPhase(tree, operation, phase).FirstOrDefault(x => x.Group.AtSea) is var sailing && sailing.Group != null)
            {
                operation.HandedSailedTold = phase.Phase;
                if (sailing.Group.SailedAt >= sailing.Node.TaskedAt)
                    _state.Tell(side, $"{holder.Commander}: {sailing.Group.Name} has sailed for Operation {operation.Name}, phase {phase.Phase}.", MessageKind.Admiralty, MessageLevel.Routine,
                        sailing.Group.Position, sailing.Group.Id);
            }
        }

        // The groups on a handed phase, its first slot first.
        private List<(CommandNode Node, TaskForce Group)> OnPhase(CommandTree tree, AdmiraltyOperation operation, AdmiraltyOrder phase)
        {
            string prefix = HandedPrefix(operation, phase) + ":";
            return tree.Nodes.Where(n => n.Job?.StartsWith(prefix) == true).OrderBy(n => n.Job, StringComparer.Ordinal)
                .Select(n => (Node: n, Group: _state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId))).Where(x => x.Group != null).ToList();
        }

        // ((1.0.5, C1: he answers at once, within half an hour) His answer, at every Admiralty step, so at
        // the end of the step whose commanders' round first worked it (Operation.HandedRoundSeen; the commanders run before the Admiralty in a step), once:
        // - a plain no, decided at the hand-down (HandDown, Refusing): "... I cannot take Operation TRIDENT. Nothing of mine can be there before the deadline. It stays
        //   with you.", the operation his again;
        // - else, once a group of his is on it, which and when it will be there ("... is mine. DESRON 15 takes the barrier and will be on station by 10 Jun 04:00Z.").
        private void HandedAnswers()
        {
            CommandTree tree = _state.Command;
            if (tree == null)
                return;
            foreach (AdmiraltyOperation operation in _state.Operations)
            {
                // ((C1) A plain no waits for no commanders' round (none comes to a holder with no sector on Automatic): said at the
                // next Admiralty step after the hand-down.)
                if (operation.HandedTo == 0 || operation.Status != OrderStatus.Active || !operation.HandedRoundSeen && operation.HandedAnswer != HandedRefuses
                    || operation.HandedAnswer != HandedRefuses && operation.HandedAnswer != HandedWillTake && operation.HandedAnswer != HandedWaiting
                    || !(tree.Node(operation.HandedTo) is CommandNode holder) || !tree.Automatic(holder) || !(PhaseUnderWay(_state, operation) is AdmiraltyOrder phase))
                    continue;
                string side = operation.SideId, who = $"{Commanders.Who(_state, holder)}, {holder.Commander}";
                if (operation.HandedAnswer == HandedRefuses)
                {
                    string why = (operation.HandedKeptClear ?? "Nothing of his can be there before the deadline.").Replace(" of his", " of mine");
                    Returned(tree, operation);
                    _state.Tell(side, $"{who}: I cannot take Operation {operation.Name}. {why} It stays with you.", MessageKind.Admiralty, MessageLevel.Notice, phase.Area)
                        .Stops(FastForwardStop.CommanderNeedsOrders);
                    continue;
                }
                // (After "No group can go yet", the group's line without "is mine" again.)
                bool waited = operation.HandedAnswer == HandedWaiting;
                if (OnPhase(tree, operation, phase).FirstOrDefault() is var first && first.Group != null)
                {
                    operation.HandedAnswer = HandedNamed;
                    if (first.Group.AtSea && first.Group.SailedAt < first.Node.TaskedAt)
                        operation.HandedSailedTold = phase.Phase;
                    _state.Tell(side, waited ? $"{who}: {HandedTaker(phase, first.Node, first.Group, $" for Operation {operation.Name}")}"
                            : $"{who}: Operation {operation.Name} is mine. {HandedTaker(phase, first.Node, first.Group)}", MessageKind.Admiralty, MessageLevel.Routine,
                        first.Group.Position, first.Group.Id);
                }
                else if (phase.Kind == OrderKind.LandStrike && operation.HandedStruckAt >= phase.Issued)
                {
                    operation.HandedAnswer = HandedNamed;
                    operation.HandedSailedTold = phase.Phase;
                    string at = TimeText.At(operation.HandedStruckAt, _state.Now);
                    _state.Tell(side, waited ? $"{who}: the first strike for Operation {operation.Name} went in at {at}." : $"{who}: Operation {operation.Name} is mine. The first strike went in at {at}.",
                        MessageKind.Admiralty, MessageLevel.Routine, phase.Area);
                }
                // ((1.0.5: says so at once) His groups there but none could go at this first round: said now, with the reason the line
                // after HandedShortHours gives (Operation.HandedKeptClear, AI/RegionCommand.HandedWhy); he keeps it and sends a group when one is free.)
                else if (!waited)
                {
                    operation.HandedAnswer = HandedWaiting;
                    string why = Bracketed(operation.HandedKeptClear);
                    _state.Tell(side, $"{who}: Operation {operation.Name} is mine. No group can go yet{why}.", MessageKind.Admiralty, MessageLevel.Routine, phase.Area);
                }
            }
        }

        // ((1.0.5, C1) A reason in brackets after a line: " (<reason>)", never with the staff's own full stop inside them; "" with none.)
        internal static string Bracketed(string reason) => string.IsNullOrWhiteSpace(reason) ? "" : $" ({reason.Trim().TrimEnd('.')})";

        // ((1.0.5, C1) An operation handed down in a save from before C1 (its HandedAnswer still the field's default): its marks as if
        // all had been said, so nothing is told again or refused on loading: answered (a group named if one is on it), the phase under way's sailing and the phases
        // before it told. (CampaignSave.Read, after the map's own migration.)
        internal static void HandedFromOlderSave(CampaignState state)
        {
            foreach (AdmiraltyOperation operation in state.Operations)
            {
                if (operation.HandedAnswer != HandedOlderSave || operation.HandedTo == 0 || operation.Status != OrderStatus.Active)
                    continue;
                // ((C1) Whatever the phase: with none under way at loading (between two phases), the operation's own jobs and its last
                // completed phase.)
                AdmiraltyOrder phase = PhaseUnderWay(state, operation);
                string prefix = phase != null ? HandedPrefix(operation, phase) + ":" : $"{HandedJob}{operation.Id}:";
                int done = state.AdmiraltyOrders.Where(p => p.OperationId == operation.Id && p.Status == OrderStatus.Completed).Select(p => p.Phase).DefaultIfEmpty(0).Max();
                operation.HandedRoundSeen = true;
                // (None on it: as if "No group can go yet" had been said, so a group taking it later is told without "is mine".)
                operation.HandedAnswer = state.Command?.Nodes.Any(n => n.Job?.StartsWith(prefix) == true) == true ? HandedNamed : HandedWaiting;
                operation.HandedSailedTold = phase?.Phase ?? done;
                operation.HandedDoneTold = done;
            }
        }

        // ((1.0.5, C1) His answer's second sentence: the group, what it takes, where and by when, rounded up to the hour: at sea, along
        // the route just plotted for it (RouteNm, to its first point inside the phase's area); in port, as the staff reckons a group's reach (Arrives: RouteFactor on the
        // straight line), at its speed.)
        // `forOperation`: " for Operation X" after what it takes, when "is mine" is not said with it.
        private string HandedTaker(AdmiraltyOrder phase, CommandNode node, TaskForce group, string forOperation = "")
        {
            string word = phase.Kind switch
            {
                OrderKind.CapturePort or OrderKind.LandBeach => "landing",
                OrderKind.LandStrike => "strike",
                OrderKind.FleetAction => "fleet action",
                OrderKind.CoverConvoy => "escort",
                OrderKind.Interdict => "raid",
                OrderKind.PrepareBeach => "beach approaches",
                _ => PhaseWord(phase),
            };
            TaskForce convoy = phase.Kind == OrderKind.CoverConvoy ? _state.TaskForces.FirstOrDefault(c => c.Id == phase.TargetId) : null;
            GeoPoint at = convoy?.Position ?? node.Work?.Point ?? phase.Area;
            string place = convoy != null ? $"with {convoy.Name.Split(':')[0]}" : _state.Base(phase.BaseId) is BaseDefinition b ? $"off {b.name}" : "on station";
            double nm = GeoPoint.DistanceNm(group.Position, at), knots = group.SpeedKnots * Movement.MapFactor(group);
            if (nm <= phase.AreaNm)
                return $"{group.Name} takes the {word}{forOperation} and is {place} now.";
            if (knots <= 0)
                return $"{group.Name} takes the {word}{forOperation}.";
            DateTime eta = _state.Now.AddHours((group.AtSea && RouteNm(group, at, phase.AreaNm) is double route ? route : nm * RouteFactor) / knots);
            DateTime hour = new DateTime(eta.Year, eta.Month, eta.Day, eta.Hour, 0, 0, eta.Kind);
            return $"{group.Name} takes the {word}{forOperation} and will be {place} by {TimeText.At(hour < eta ? hour.AddHours(1) : hour)}.";
        }

        // ((1.0.5, C1) How far a group sails along its route until a point of it lies within `within` nm of `at` (its whole route if none does); null with no route.)
        internal static double? RouteNm(TaskForce group, GeoPoint at, double within)
        {
            if (group.Route.Count == 0)
                return null;
            double nm = 0;
            GeoPoint from = group.Position;
            foreach (RoutePoint point in group.Route)
            {
                nm += GeoPoint.DistanceNm(from, point.Point);
                from = point.Point;
                if (GeoPoint.DistanceNm(from, at) <= within)
                    break;
            }
            return nm;
        }

        // --- What the screens say ------------------------------------------------------------------------------------------------

        // The commander carrying it out; null when none.
        public CommandNode HandedHolder(AdmiraltyOperation operation) => operation == null || operation.HandedTo == 0 ? null : _state.Command?.Node(operation.HandedTo);

        // Those handed down under way now: the header's line.
        public int HandedCount => _state.Operations.Count(o => o.HandedTo != 0 && o.Status == OrderStatus.Active && _state.IsPlayerSide(o.SideId));

        // A hold's "2 of 3 warships on station"; any other phase's progress as he reads it for his own.
        public string HandedStation(AdmiraltyOrder phase)
        {
            if (!HoldsArea(phase))
                return ProgressOf(phase);
            string ships = phase.Kind == OrderKind.CableTap ? (HoldNeeded(phase) == 1 ? "boat" : "boats") : phase.Kind == OrderKind.ClearRoute ? "anti-submarine ships" : "warships";
            return $"{Math.Min(HoldingThere(phase), HoldNeeded(phase))} of {HoldNeeded(phase)} {ships} on station";
        }

        // Its line on the card: on station and the hours held, for a hold.
        public string HandedProgress(AdmiraltyOrder phase) =>
            HoldsArea(phase) ? $"{HandedStation(phase)}, {Math.Min(phase.Progress, phase.Required):0} of {phase.Required} h held" : ProgressOf(phase);

        // DOING NOW: who is on it and what they are at.
        public string HandedDoing(AdmiraltyOperation operation)
        {
            CommandTree tree = _state.Command;
            if (tree == null || operation == null || !(PhaseUnderWay(_state, operation) is AdmiraltyOrder phase))
                return "";
            string prefix = HandedPrefix(operation, phase) + ":";
            List<TaskForce> groups = tree.Nodes.Where(n => n.Job?.StartsWith(prefix) == true).Select(n => _state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId)).Where(t => t != null).ToList();
            if (groups.Count == 0)
                return phase.Kind == OrderKind.LandStrike && operation.HandedStruckAt >= phase.Issued
                    ? $"His last strike went in at {TimeText.At(operation.HandedStruckAt, _state.Now)}."
                    : "No group of his is free for it yet.";
            string names = groups.Count == 1 ? groups[0].Name : groups.Count == 2 ? $"{groups[0].Name} and {groups[1].Name}" : $"{groups[0].Name}, {groups[1].Name} and {groups.Count - 2} more";
            string port = _state.Base(phase.BaseId)?.name ?? "the target";
            if (HoldsArea(phase))
            {
                bool there = groups.Any(t => t.AtSea && GeoPoint.DistanceNm(t.Position, phase.Area) <= phase.AreaNm);
                return $"{names} {(there ? "on" : "sailing for")} the {PhaseWord(phase)}, {HandedStation(phase)}.";
            }
            return phase.Kind switch
            {
                OrderKind.CapturePort => $"{names} landing at {port}.",
                OrderKind.LandBeach => $"{names} landing on the beach {Landings?.BeachPlace(phase.CellId)}.",
                OrderKind.LandStrike => $"{names} closing to strike {phase.SiteName ?? port}.",
                OrderKind.FleetAction => $"{names} hunting the enemy's main force.",
                OrderKind.DefendBase => $"{names} hunting the landing force.",
                OrderKind.CoverConvoy => $"{names} with the convoy.",
                OrderKind.Interdict => $"{names} raiding the lanes into {port}.",
                _ => $"{names} at work.",
            };
        }
    }
}
