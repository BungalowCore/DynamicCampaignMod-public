using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework F1: the player's commanders run the same Commander code as the enemy, limited
    // to their area and steered by the settings above) The player's task force commanders: the side AI's Commander run for the player's side
    // (CampaignAI.UpdateCommand, every CampaignAI.PlanEveryHours from what the side knows, SideView: the fog respected; (1.0.5, A1) on the truth
    // since, ViewFor, his side's map unchanged), but only over his task
    // forces on Automatic (CommandTree), and only their own work. None of the side-wide jobs (Plan) ever runs for the player: no purchases
    // (none for any AI side since rework P2), no reorganising of his groups in port, no landings, no supply priorities or lane changes, no base strikes, no air missions, no
    // war plan. ((Rework F2) Air missions only as his base commanders and his carrier task forces' commanders fly them, each its own aircraft:
    // AI/BaseCommand, after the task forces in each round.) ((Rework F3-2) Before them, his fleet and region commanders (AI/RegionCommand): a
    // region's give its task forces work inside it and set its lanes' escorts within its cap; a fleet's move task forces between its regions,
    // set their stances and fire its land-attack strikes: still no purchases, no landings.) Each automatic task force, each round:
    // - chasing (CommandChaseTask): it breaks off when it needs port (damaged, low on weapons or fuel: AiTask.NeedsPort) or is outmatched now
    //   (its strength against the target's under its stance's odds, CommandRules.Accepts);
    // - at sea, needing port: its mission put away, home (ReturnTask, AiTask.GoHome: the port that best makes good what it lacks);
    // - a carrier kept back ("don't commit the carrier"): an enemy surface group known within CommandRules.CarrierStandOffNm, it
    //   opens the range (CommandMoveTask);
    // - else the best target it may take (Target): a known enemy within its stance's reach (Hold 100 nm, Attack 300 nm; reactions
    //   ignore its border), not past its border by more than the pursuit (CommandRules.PursuitNm), inside the player's "don't go past" area,
    //   allowed by its rules of engagement, strong enough to take on (the stance's odds), weighed by the ranked priorities (×2, ×1.5, ×1) and its
    //   distance: its mission put away, chased (CommandChaseTask);
    // - else its mission (CommandNode.Work) taken up again if it isn't on it (back from a chase or from port); one that can't be (the escorted
    //   convoy in port, the group followed gone) is done: the player is told it needs orders (the fast-forward stop CommanderNeedsOrders), and it
    //   holds where it is on a free hand meanwhile;
    // - on a free hand (no mission when handed over): it reacts within CommandRules.FreeHandNm of where it was handed over and, idle,
    //   goes back there;
    // - in port with work to do and ready to sail (AiTask.ReadyToSail): out (CommandSortieTask), its mission taken up at sea.
    // Every CommandRules.SitrepHours each tells what it is doing (one routine line in the feed per commander).
    internal sealed partial class Commander
    {
        // ((1.0.5, A1: the allied commanders plan on the truth; straight at it, on intelligence)
        // His side's two pictures in a round: the fog view CampaignAI hands in (his side's contacts, as before) and the truth view made from it
        // (TruthOf: SideView.AlliedTruth), built at the first commander that plans on the truth (Knowledge.Truth with its node: one on
        // Automatic) and kept for that fog view alone, so at most once a round (a look between rounds, CommandReact, makes its own at most once)
        // and never when no such commander plans. Each commander reads the one Knowledge.Truth gives it: never a flip by side id, which would
        // reach his map, the Admiralty and every other reader of his side.
        internal Func<SideView, SideView> TruthOf;
        private SideView _truthFrom, _truth;

        internal SideView ViewFor(SideView view, CommandNode node)
        {
            if (!ForPlayer || TruthOf == null || view == null || !view.FogOfWar || !Knowledge.Truth(_state, view.SideId, node))
                return view;
            if (!ReferenceEquals(_truthFrom, view))
                (_truth, _truthFrom) = (TruthOf(view), view);
            return _truth;
        }

        // ((1.0.5, A1) A commander seen to between rounds (CommandAgain): the last round's truth view brought up to
        // now (SideView.AlliedAgain) while under CampaignAI.PlanEveryHours old, else a whole one (ViewFor); once per fog view.
        private SideView _againFrom, _again;

        internal SideView ViewAgainFor(SideView view, CommandNode node)
        {
            if (!ForPlayer || TruthOf == null || view == null || !view.FogOfWar || !Knowledge.Truth(_state, view.SideId, node))
                return view;
            if (_truth == null || _truth.SideId != view.SideId || (view.Now - _truth.Now).TotalHours >= CampaignAI.PlanEveryHours)
                return ViewFor(view, node);
            if (!ReferenceEquals(_againFrom, view))
                (_again, _againFrom) = (SideView.AlliedAgain(_state, view, _truth), view);
            return _again;
        }

        // ((1.0.5, A1) The air commanders' look between rounds (CommandReact, every ReactEveryMinutes while an enemy
        // flight is up): the fog view with the truth of the enemy's flights alone (SideView.AlliedAir), not a whole truth view; once per fog view.
        private SideView _airFrom, _air;

        internal SideView AirViewFor(SideView view, CommandNode node)
        {
            if (!ForPlayer || TruthOf == null || view == null || !view.FogOfWar || !Knowledge.Truth(_state, view.SideId, node))
                return view;
            if (!ReferenceEquals(_airFrom, view))
                (_air, _airFrom) = (SideView.AlliedAir(_state, view), view);
            return _air;
        }

        // ((1.0.5, A1, rule 5: while the player's side holds no contact on the enemy, no feed line, node.Doing, sitrep, MISSION panel
        // text or map tooltip may give its name, class, strength or exact position) Whether his side holds `enemy` as a contact (Detection's,
        // from any unit of his side, allied ones included): always in a fog view (it holds only those) and with the campaign's fog off.
        internal bool HeldBySide(SideView view, KnownEnemy enemy) => enemy != null && HeldBySide(_state, view.SideId, enemy.MoverId, view.FogOfWar);

        internal static bool HeldBySide(CampaignState state, string sideId, int enemyId, bool fogView = false) =>
            fogView || !Knowledge.SensorsSweep(state) || !state.IsPlayerSide(sideId) || state.IntelOf(sideId).Contacts.ContainsKey(enemyId);

        // ((1.0.5, A1) Whether `enemy` is named as his side knows it: its contact identified (a truth view knows every group's make-up; his lines
        // name only what his side has identified, as before).)
        private bool NamedFor(SideView view, KnownEnemy enemy) =>
            view.FogOfWar || !ForPlayer || !Knowledge.SensorsSweep(_state) ? enemy.Identified
            : _state.IntelOf(view.SideId).Contacts.TryGetValue(enemy.MoverId, out Contact c) && c.Identified;

        // ((1.0.5, A1: the group sails directly at the enemy and says it is acting on an intelligence report of a
        // contact in that area) What a commander says in place of a line that would name an enemy his side does not hold: "acting on an
        // intelligence report of a contact 150 nm north-east of Guam", the distance from the nearest base of any side to it rounded to the
        // nearest ReportRoundNm, an eight-point bearing in words; "off Guam" under ReportOffNm.)
        public const double ReportRoundNm = 50, ReportOffNm = 25;
        public const string ReportedContact = "a reported contact";

        internal static string IntelReport(CampaignState state, GeoPoint at) => $"acting on an intelligence report of a contact {IntelWhere(state, at)}";

        // ((1.0.5, A1: a group turning away says why, as the same report) Its words when it opens the range, keeps out
        // of sight or breaks off from an enemy his side does not hold.)
        internal static string IntelStandOff(CampaignState state, GeoPoint at) => $"opening the range on an intelligence report of a contact {IntelWhere(state, at)}";

        internal static string IntelConceal(CampaignState state, GeoPoint at) => $"keeping out of sight on an intelligence report of a contact {IntelWhere(state, at)}";

        internal static string IntelBrokeOff(CampaignState state, GeoPoint at) => $"broke off on an intelligence report of a stronger force {IntelWhere(state, at)}";

        // Where, in a report: "150 nm north-east of Guam", "off Guam".
        internal static string IntelWhere(CampaignState state, GeoPoint at)
        {
            BaseDefinition nearest = null;
            double nm = double.MaxValue;
            foreach (BaseDefinition b in state.Definition.bases)
            {
                double d = GeoPoint.DistanceNm(state.Position(b), at);
                if (d < nm || d == nm && nearest != null && string.CompareOrdinal(b.id, nearest.id) < 0)
                    (nearest, nm) = (b, d);
            }
            if (nearest == null)
                return "at sea";
            if (nm < ReportOffNm)
                return $"off {nearest.name}";
            double rounded = Math.Round(nm / ReportRoundNm, MidpointRounding.AwayFromZero) * ReportRoundNm;
            return $"{rounded:0} nm {Sim.Rescues.CompassWord(GeoPoint.BearingDeg(state.Position(nearest), at))} of {nearest.name}";
        }

        // ((1.0.5, A1: the intelligence report is said ONCE per group and enemy) Whether `node`'s commander says a
        // report of `enemyId` now: the first time only, remembered in CommandNode.Reported (saved with the tree). Forgotten once his side holds
        // that enemy (the named lines take over; lost again, a new report may be said) or the enemy is no longer at sea (ForgetReports).
        internal static bool FirstReport(CommandNode node, int enemyId)
        {
            if (node == null || node.Reported.Contains(enemyId))
                return false;
            node.Reported.Add(enemyId);
            return true;
        }

        private void ForgetReports(SideView view, CommandNode node)
        {
            if (node.Reported.Count > 0)
                node.Reported.RemoveAll(id => _state.Mover(id) == null || HeldBySide(_state, view.SideId, id));
        }

        // ((1.0.5, A1) A region's hunt of an enemy his side does not hold: the MISSION panel says "investigating a reported contact", not the
        // box's exact place (Missions.Describe), until his side holds it. Its own intercepts ("intercept:<id>",
        // RegionCommand.Jobs) and the hunts of an operation's phase, its fleet's own ("op:") or one handed down ("hand:"), at the phase's target.)
        // (("Held" was any contact, even one 12 h stale, and the text then placed the box at the enemy's true
        // position) Its place only while his side's contact on that enemy is fresh (Locate's age); held on a stale one, "hunting Frunze Group"
        // (as his side has identified it, else "an enemy surface group"), no place: his map shows the contact's own faded marker. Null: today's
        // text (not such a hunt, or a fresh contact).)
        internal static string HuntWithoutPlace(CampaignState state, Mover mover)
        {
            if (mover?.Mission?.Kind != MissionKind.Hunt || !state.IsPlayerSide(mover.SideId) || !(state.Command?.NodeOf(mover.Id) is CommandNode node))
                return null;
            int enemy = HuntedEnemy(state, node);
            if (enemy == 0 || !Knowledge.SensorsSweep(state))
                return null;
            if (!state.IntelOf(mover.SideId).Contacts.TryGetValue(enemy, out Contact c))
                return $"investigating {ReportedContact}";
            if ((state.Now - c.LastSeen).TotalHours <= CampaignAI.LocateHours / Contact.MapFactor(c.Kind))
                return null;
            string name = c.Identified && state.TaskForces.FirstOrDefault(t => t.Id == enemy) is TaskForce known ? known.Name
                : c.Kind == ContactKind.Submarine ? "an enemy submarine" : "an enemy surface group";
            return $"hunting {name}";
        }

        // The enemy group a region's job hunts, by its key: an intercept's own, an operation phase's target; 0: none.
        // ((Missions.Describe reads it, and the MISSION panel, the details window and the bottom bar call Describe at
        // each of their refreshes) Worked out once a job: kept on the node (CommandNode.HuntedJob, not saved, made again after a load).)
        internal static int HuntedEnemy(CampaignState state, CommandNode node)
        {
            string job = node?.Job;
            if (job == null)
                return 0;
            // ((1.0.5, A1) An operation's job: its phase's target read live (HuntedPhase), as Admiralty.FollowHulls and
            // Regrouped move it to another group under the same key; else the box would be placed on an unseen group's true position.)
            if (ReferenceEquals(job, node.HuntedJob) || job == node.HuntedJob)
                return node.HuntedPhase?.TargetId ?? node.HuntedId;
            int found = FindHunted(state, job, out bool keep, out AdmiraltyOrder phase);
            if (keep)
                (node.HuntedJob, node.HuntedId, node.HuntedPhase) = (job, found, phase);
            return found;
        }

        // `keep`: the answer stands for the job (not an operation's phase not yet under way); `phase`: an operation's phase, its target live.
        private static int FindHunted(CampaignState state, string job, out bool keep, out AdmiraltyOrder phaseOf)
        {
            keep = true;
            phaseOf = null;
            if (job.StartsWith(InterceptJob, StringComparison.Ordinal))
                return int.TryParse(job.Substring(InterceptJob.Length), out int id) ? id : 0;
            bool op = job.StartsWith(OperationJob, StringComparison.Ordinal), handed = job.StartsWith(Admiralty.HandedJob, StringComparison.Ordinal);
            if (!op && !handed)
                return 0;
            string[] parts = job.Substring(op ? OperationJob.Length : Admiralty.HandedJob.Length).Split(':');
            if (parts.Length < 2 || !int.TryParse(parts[0], out int operation) || !int.TryParse(parts[1], out int phase))
                return 0;
            phaseOf = op
                ? state.Command?.Held.FirstOrDefault(h => h.Operation?.Id == operation && h.Phase?.Phase == phase)?.Phase
                : state.Operations.FirstOrDefault(o => o.Id == operation) is AdmiraltyOperation handedOp && Admiralty.PhaseUnderWay(state, handedOp) is AdmiraltyOrder under
                  && under.Phase == phase ? under : null;
            int target = phaseOf?.TargetId ?? 0;
            keep = target != 0;
            return target;
        }

        // ((1.0.5, A1) An order of a commander's taken up again without Missions' routine line (Missions.Quietly):
        // a hunt's box moved after its enemy, a hunt given on a reported contact, a commander's hunt of an enemy taken up again.)
        internal static string RetakeQuietly(AiContext context, TaskForce group, GroupMission work) =>
            context?.Missions is Missions missions ? missions.Quietly(() => Retake(context, group, work)) : Retake(context, group, work);

        public const string InterceptJob = "intercept:", OperationJob = "op:";

        // (Rework F1) The player's commanders' round (CampaignAI.UpdateCommand).
        public void Command(SideView view, SideAiState ai, AiContext context, CommandTree tree)
        {
            _seaLanes = context?.Lanes;
            // ((Rework F3-2) The region commanders' lane escorts and the fleet commanders' land-attack strikes: AI/RegionCommand.)
            _attrition = context?.Attrition;
            _strikes = context?.Missions?.Strikes;
            // ((1.0.5, A4) RouteDanger's context for the capital groups' air: AI/AlliedCapital.)
            _capitalContext = context;
            Forget(ai);
            // (A task of a group taken back by the player, or gone: dropped. CommandTree.Sync drops them too, at once.)
            // ((Rework F2) Not an air mission's: its flight (or its arming) flies its mission out, its base or carrier taken back or not.
            // ((1.0.3, A2) A base's taken back is recalled instead: AI/BaseCommand.DropUncommanded.))
            ai.Tasks.RemoveAll(t => !t.Alive(_state) || t is not AirMissionTask && !tree.Automatic(t.MoverId));
            // ((Rework F3-2) First the fleet and region commanders, so that the work they give their task forces is taken up in this round:
            // AI/RegionCommand.)
            CommandRegions(view, ai, context, tree);
            // ((1.0.5, B2) A landing on one of his side's bases a group is now sent against: told before the strikes' lines.)
            LandingDefenceLines(view, ai, tree, final: false);
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n)).OrderBy(n => n.Id).ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId);
                if (group == null || group.Ships.Count == 0 || group.Convoy != null)
                    continue;
                // ((1.0.5, A1) Each by the picture its commander plans on: ViewFor.)
                CommandOne(ViewFor(view, node), ai, context, tree, node, group);
            }
            // ((Rework F2) Then the base commanders and the carriers' air wings: AI/BaseCommand.)
            CommandAir(view, ai, context, tree);
            // ((1.0.5, B5) Every 6 h, a squadron of theirs moved toward the threat: AI/AlliedAirBasing.)
            AlliedForwardBase(view, ai, tree);
            // ((1.0.5, B2) What was done this round against a landing on one of his side's bases, told once: AI/AlliedLandingDefence.)
            LandingDefenceLines(view, ai, tree, final: true);
            Sitreps(tree);
        }

        // ((Audit H05) A sortie its port refused (the weather, no way out): tried again this much later.)
        public const double SortieRetryHours = 1;

        // ((Audit L05: any task over reran the whole round, every fleet, sector, task force and base, at the next step) The groups whose task
        // ended at the last step (CampaignAI.UpdateCommand), each seen to by its own commander alone, as in a round (its mission back, port),
        // in the order given; the round itself keeps its time.
        public void CommandAgain(SideView view, SideAiState ai, AiContext context, CommandTree tree, List<int> groups)
        {
            _seaLanes = context?.Lanes;
            _attrition = context?.Attrition;
            _strikes = context?.Missions?.Strikes;
            _capitalContext = context;
            foreach (int id in groups)
            {
                CommandNode node = tree.NodeOf(id);
                if (node == null || node.Level != CommandLevel.TaskForce || !tree.Automatic(node))
                    continue;
                // (A free hand under a fleet or sector commander waits for the round, where that commander gives its work
                // before CommandOne, as before; alone, CommandOne would send it home and the commander would pass it over.)
                if (node.FreeHand && !tree.PlayerIsSuperior(node))
                    continue;
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == id);
                if (group == null || group.Ships.Count == 0 || group.Convoy != null)
                    continue;
                // ((1.0.5, A1) The round's truth brought up to now: ViewAgainFor.)
                // ((1.0.5, A4) Between rounds: no way-out search, AlliedCapital.KeepClear.)
                _betweenRounds = true;
                try
                {
                    CommandOne(ViewAgainFor(view, node), ai, context, tree, node, group);
                }
                finally
                {
                    _betweenRounds = false;
                }
            }
        }

        private void CommandOne(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode node, TaskForce group)
        {
            AiTask task = ai.TaskOf(group.Id);
            // ((Rework F4) Its commander's traits: AI/CommanderTraits (when it goes to port, the odds it holds on at).)
            CommanderTraits.Forget(node, view.Enemies);
            // ((1.0.5, A1) Its reports of enemies now held or gone forgotten: FirstReport.)
            ForgetReports(view, node);
            if (task is CommandChaseTask chase)
            {
                KnownEnemy target = view.Enemies.FirstOrDefault(e => e.MoverId == chase.TargetId);
                // ((1.0.5, A1) Given on a report and held by his side since: named from now on as his side knows it, today's lines.)
                if (chase.TargetName == ReportedContact && target != null && HeldBySide(view, target))
                    chase.TargetName = EnemyName(view, target);
                string why = CommanderTraits.NeedsPort(context, node, group) is string port ? port
                    // ((1.0.1 package 5, item 20, "1. Count what joins, never below even") Against the target and what would join it.)
                    // ((1.0.1 package 5) And what would join us there.)
                    : target != null && !TakesOn(view, node, group, target, Alone(group), holdOn: true) ? "outmatched" : null;
                if (why == null)
                    return;
                ai.Tasks.Remove(chase);
                group.Route.Clear();
                group.DestinationPortId = null;
                Did(node, group, $"broke off from {chase.TargetName ?? "the enemy"} ({why})", stop: true);
                // ((Rework F4, traits.json "blockade_runner") A break-off from a stronger enemy: its commander's deed.)
                if (why == "outmatched")
                    Commanders.BrokeOff(_state, node);
                task = null;
            }
            // ((1.0.1 package 5: allied ships should not just hang in port) Covering elsewhere after a break-off
            // (AI/CommanderOdds.Cover): back to its goal at the first plan the odds there are even (EvenAtGoal).
            if (task is CommandMoveTask { Cover: true } cover && EvenAtGoal(view, node, group))
            {
                ai.Tasks.Remove(cover);
                group.Route.Clear();
                task = null;
            }
            // ((1.0.1 package 5, item 20) Below even against what would join where it is, counting what joins us: it breaks off (BreakOff), to
            // other work at even odds, to port only for fuel, weapons or repairs or with nothing else fitting. Not again on its way to cover.)
            // ((1.0.5, A3) Nor a converge's shadow holding off outside his contact range (AlliedConverge.ShadowHolding): caught, it breaks off;
            // nor one let go and led round him (CommandMoveTask.Clearing).)
            // ((1.0.5, A4: kept safe, breaks off early) A carrier or battleship group kept safe that finds itself
            // inside the reach of an enemy group, a submarine his side holds or an enemy air base moves away BEFORE the odds are weighed where it
            // is: it keeps its distance rather than be broken off at it (AI/AlliedCapital.KeepClear; a cover after a break-off given up for it).
            // Its way out not cornered, no odds break-off on it (it is leaving); cornered, today's odds and break-off decide. (Looked at again on its way out (he still closing: a new point), and on any other move of its commander's ("back to its area").)
            // ((1.0.5, A4) Cornered and making for port, clear of him again: its work taken up by the usual rules.)
            if (task is ReturnTask cornered && KeptSafe(node, group) && ClearAgain(view, ai, node, group, cornered))
                task = null;
            // (Making for port cornered: looked at again each round, a way out taken when one opens.)
            if (group.AtSea && (task is null or CommandMoveTask { Clearing: false } || task is ReturnTask { KeptClearOf: > 0 } && !_betweenRounds) && KeptSafe(node, group) && CommanderTraits.NeedsPort(context, node, group) == null
                && (KeepClear(view, ai, node, group) || task == null && WayHolds(view, tree, node, group)))
                return;
            if (group.AtSea && task is not ReturnTask && !(task is CommandMoveTask { Cover: true } or CommandMoveTask { Clearing: true } or CommandMoveTask { KeepingClear: true })
                && !ShadowHolding(context, group, task) && BreakOff(view, ai, context, tree, node, group, task))
                return;
            // ((1.0.5, A4's fix round, item 5) A capital group kept safe on its way home keeps out of the hard distances when a way round
            // exists: AI/AlliedCapital.KeepHomeClear.)
            if (task is ReturnTask { Ordered: true } going)
                KeepHomeClear(view, context, node, group, going);
            if (task != null)
                return;
            if (!group.AtSea)
            {
                // (Sent home by Return to port and in: its mission done. A reserve in that port now (its superior's), the
                // player told it needs orders when he is its superior. (Put into another port on the way, needing it sooner
                // (AiTask.NeedsPort: home to the nearest that can mend it): said so, not "as ordered".)
                // ((Arriving after its own resupply trip is quiet) Under its commander, Return to port done is no call for orders:
                // a reserve in that port, quiet, a routine line once refitted (Refitting, below); the port it put into said when not the one ordered.
                // Its superior, when not the player, is the one to task it (AwaitsSuperior).)
                // (Not a Captain's ship handed his task force's port while she lies in another
                // (Admiralty.Reinforcements): she has not been there yet, so her work stands and she sails for it below.)
                bool joining = node.Job?.StartsWith(Admiralty.ReinforceJob, StringComparison.Ordinal) == true && group.PortId != node.Work?.BaseId;
                if (node.Work?.Kind == MissionKind.ReturnToPort && !joining)
                {
                    string here = _state.Base(group.PortId)?.name, ordered = _state.Base(node.Work.BaseId)?.name;
                    bool asOrdered = group.PortId == node.Work.BaseId;
                    node.Work = null;
                    node.FreeHand = true;
                    node.HandedOverAt = group.Position;
                    node.HomePortId = group.PortId;
                    node.Refitting = true;
                    node.AwaitsSuperior = !tree.PlayerIsSuperior(node);
                    Did(node, group, asOrdered ? $"in {here} as ordered, refitting" : $"put into {here} instead of {ordered}, refitting", quiet: true);
                    return;
                }
                // (Refitted after a trip of its own: one routine line, then a ready reserve (or its mission taken up, below).)
                if (node.Refitting && AiTask.ReadyToSail(context, group))
                {
                    node.Refitting = false;
                    _state.Tell(group.SideId, $"{group.Name} is refitted and ready in {_state.Base(group.PortId)?.name}.", MessageKind.Fleet, MessageLevel.Routine, group.Position, group.Id);
                }
                // (In port with a mission to go back to, ready: out, its mission taken up at sea. On a free hand (no mission): a
                // group in port without a mission is its superior's to use as it pleases. The player its superior (the Theatre, every task
                // force's in F1): a ready reserve, out only for a target it would take on from there, else it waits in port. Another commander
                // its superior (F3's sector or fleet): that commander's to send out (F3 tasks it there; here it waits).)
                bool reserve = node.FreeHand && tree.PlayerIsSuperior(node);
                // ((Audit H05: a group of patrol craft held in by a gale was sent out, refused and sent again every step, a whole round each
                // time) A sortie refused lately (CommandSortieTask, CampaignAI.UpdateCommand) not tried again for SortieRetryHours; the sea
                // outside too rough for its patrol craft (WeatherEffects.SortieRefused): it waits in port, no sortie given.)
                if (node.SortieFailedAt != default && (_state.Now - node.SortieFailedAt).TotalHours < SortieRetryHours)
                    return;
                // ((1.0.1 package 5: allied ships should not just hang in port) Broken off and in for fuel, weapons
                // or repairs: out again when ready, for its mission at even odds there or for other work at even odds (at sea below); in port
                // only while nothing at all fits, looked at again at the next plan.)
                if (node.BrokeOffAt != default && node.Work != null && AiTask.ReadyToSail(context, group) && !EvenAtGoal(view, node, group) && CoverPlace(view, node, group) == null)
                {
                    Did(node, group, $"waiting in {_state.Base(group.PortId)?.name}: nowhere at even odds", quiet: true);
                    return;
                }
                if (AiTask.ReadyToSail(context, group) && (node.Work != null || reserve && Target(view, ai, node, group) != null))
                {
                    if (_orders?.Weather?.SortieRefused(group) != null)
                    {
                        Did(node, group, $"waiting in {_state.Base(group.PortId)?.name} for the sea to go down", quiet: true);
                        return;
                    }
                    Assign(ai, new CommandSortieTask { MoverId = group.Id });
                    // (Tried again after a refusal: said once, at the first try. The retry itself: the first round after SortieRetryHours,
                    // within half an hour more; a refusal older than that, long forgotten, is no retry.)
                    bool retry = node.SortieFailedAt != default && (_state.Now - node.SortieFailedAt).TotalHours < SortieRetryHours + CampaignAI.PlanEveryHours;
                    // ((1.0.5, A2, rule 5: a patrol given says today's sector order line once; a patrol kept says nothing) Its
                    // sector's patrol: the order line said it (RegionCommand.Give); out of port for it, nothing more. (Its Doing keeps its station and reason: RegionCommand puts it back while it sails.)
                    // ((1.0.5, B2) Nor a guard sent against a landing: its order's words name the base, AlliedLandingDefence.DefendsAgainstLanding.)
                    if (!SectorPatrol(node) && !DefendsAgainstLanding(node))
                        Did(node, group, node.Work != null ? "sailing to take up its mission again" : "sailing to meet a threat", quiet: retry);
                }
                return;
            }
            // ((Audit H05) Out, however it went: a refusal before is forgotten.)
            node.SortieFailedAt = default;
            string needs = CommanderTraits.NeedsPort(context, node, group);
            if (needs != null)
            {
                bool noWayHome = ai.HomeFailed.TryGetValue(group.Id, out DateTime failed) && (_state.Now - failed).TotalHours < StationTask.HomeRetryHours;
                if (!noWayHome)
                {
                    PutAway(group);
                    Assign(ai, new ReturnTask { MoverId = group.Id });
                    node.Refitting = true;
                    Did(node, group, $"returning to port ({needs})");
                    return;
                }
            }
            if (StandOff(view, ai, node, group) || Conceal(view, ai, node, group))
                return;
            // ((Audit M11) Not with less fuel than a chase runs on (CommandChaseTask ends at once under InterceptTask.ResupplyFuel): a poor
            // planner's group, home only at 20 %, was given a chase that ended on its first step, every step.)
            if (needs == null && Logistics.FuelLevel(group) >= InterceptTask.ResupplyFuel && Target(view, ai, node, group) is KnownEnemy enemy)
            {
                PutAway(group);
                // ((1.0.5, A1: straight at it, on intelligence) An enemy his side does not hold: neither named nor
                // placed; said once, as an intelligence report of a contact in that area (IntelReport), the chase "a reported contact".)
                bool held = HeldBySide(view, enemy);
                string name = held ? EnemyName(view, enemy) : ReportedContact;
                Assign(ai, new CommandChaseTask
                {
                    MoverId = group.Id, TargetId = enemy.MoverId, TargetName = name, Border = Border(node, group), Limit = node.Steering.Limit?.ToList(),
                });
                // (The report said once per group and enemy (FirstReport): a hunt of its sector's on it said it.)
                Did(node, group, held ? $"intercepting {name}" : IntelReport(_state, enemy.Position), quiet: !held && !FirstReport(node, enemy.MoverId), stop: true);
                if (!held)
                    node.Doing = $"intercepting {ReportedContact}";
                return;
            }
            if (group.Mission != null)
                return;
            // ((Rework G9) A landing group that has put its battalions ashore goes home to embark again (Invasions.Reembark), not idling off the beach.)
            // ((Rework G9-5) A landing handed down by the player too, Theatre Commander's among them.)
            // ((P9, D2) And one carried on into his post at a promotion, still run by its commander (Admiralty.Counts): it would else idle
            // off the beach until CarriedOnDone hands it to him. Carried on: it or a node above it marked CarriedOn.)
            bool carriedOn = false;
            for (CommandNode up = node; up != null && !carriedOn; up = tree.Superior(up))
                carriedOn = up.CarriedOn;
            if ((Career.On(_state) && Admiralty.Counts(tree, node, inherited: carriedOn) || node.Job?.StartsWith(Admiralty.HandedJob) == true) && Landing(group) && _invasions.Battalions(group) == 0
                && !(ai.HomeFailed.TryGetValue(group.Id, out DateTime landed) && (_state.Now - landed).TotalHours < StationTask.HomeRetryHours))
            {
                node.Work = null;
                node.Refitting = true;
                Assign(ai, new ReturnTask { MoverId = group.Id });
                Did(node, group, "returning to port to embark again");
                return;
            }
            // ((1.0.1 package 5: allied ships should not just hang in port) Broken off: its mission (or its area, on a
            // free hand) taken up again only at even odds there, counting what joins both sides and, within a day, the enemy it broke off from
            // (EvenAtGoal); meanwhile the nearest work toward it at even odds (Cover), re-checked at every plan; to port only with nothing at
            // all fitting (there, out again as soon as something fits).
            if (node.BrokeOffAt != default && (node.Work != null || node.FreeHand))
            {
                if (!EvenAtGoal(view, node, group))
                {
                    if (!Cover(view, ai, node, group))
                    {
                        Assign(ai, new ReturnTask { MoverId = group.Id });
                        node.Refitting = true;
                        Did(node, group, "returning to port (nowhere at even odds)");
                    }
                    return;
                }
                (node.BrokeOffAt, node.BrokeOffPoint, node.BrokeOffEnemy) = (default, null, 0);
            }
            // ((1.0.5, A3) A shadow let go whose work lies inside the enemy's range holds outside it until clear.)
            if (node.Work != null && group.Mission == null && HoldingClear(view, ai, context, node, group))
                return;
            // ((1.0.5, A4) A capital group's job no longer clear: let go, not sailed back to (AI/AlliedCapital).)
            if (CapitalHolds(view, tree, node, group))
                return;
            if (node.Work != null)
            {
                // ((1.0.5, A1) A commander's hunt of an enemy (HuntedEnemy) taken up again quietly, as its box moves.)
                // ((A1: the quiet retake silenced a held hunt too) Back on its hunt after a chase or a port call with
                // his side holding a fresh contact on that enemy (HeldFresh): today's "hunting near ..." said again; on a report or a stale
                // contact, still quiet. A box that merely moves stays silent (CommandRegion).)
                // ((1.0.5, A2, rule 5: "a patrol kept says nothing") Its sector's patrol taken up again (out of port, back from a chase): quietly.)
                int hunted = node.Work.Kind == MissionKind.Hunt ? HuntedEnemy(_state, node) : 0;
                string refused = hunted != 0 && !HeldFresh(view, hunted) || SectorPatrol(node) ? RetakeQuietly(context, group, node.Work) : Retake(context, group, node.Work);
                // ((1.0.5, A2) A sector's patrol keeps its station and reason in its Doing.)
                // ((1.0.5, A4) A capital group's way back to it entering a danger: let go, not sailed (AI/AlliedCapital.WayHolds).)
                if (refused == null && WayHolds(view, tree, node, group))
                    return;
                if (refused == null)
                {
                    if (!SectorPatrol(node))
                        Did(node, group, $"on its mission again ({context.Missions?.Describe(group) ?? node.Work.Kind.ToString()})", quiet: true);
                }
                else
                    NeedsOrders(tree, node, group, refused);
                return;
            }
            // (A free hand, idle: back into the port it was handed over in; else back to where it was handed over when it has strayed.)
            if (node.FreeHand && node.HomePortId != null && _state.OwnerOf(node.HomePortId) == group.SideId && group.Route.Count == 0
                && !(ai.HomeFailed.TryGetValue(group.Id, out DateTime homeFailed) && (_state.Now - homeFailed).TotalHours < StationTask.HomeRetryHours))
            {
                Assign(ai, new ReturnTask { MoverId = group.Id, PortId = node.HomePortId });
                Did(node, group, $"back to {_state.Base(node.HomePortId)?.name}", quiet: true);
            }
            else if (node.FreeHand && node.HandedOverAt is GeoPoint at && group.Route.Count == 0 && GeoPoint.DistanceNm(group.Position, at) > StationTask.StationNm
                     && _orders.Nav.TrySnapToSea(at, out GeoPoint sea) && CapitalMayReturn(view, node, group, sea))
            {
                Assign(ai, new CommandMoveTask { MoverId = group.Id, Point = sea, Why = "back to its area" });
                Did(node, group, "back to its area", quiet: true);
            }
        }

        // Its mission put away while it chases, opens the range or goes to port (its commander keeps it: CommandNode.Work), its route dropped.
        private static void PutAway(TaskForce group)
        {
            group.Mission = null;
            group.Route.Clear();
            group.DestinationPortId = null;
        }

        // The mission it works within taken up again as the player gave it (the same orders the MISSION panel gives: Sim/Missions):
        // null, or why it can't be (done or impossible now).
        internal static string Retake(AiContext context, TaskForce group, GroupMission work)
        {
            Missions missions = context.Missions;
            CampaignState state = context.State;
            if (missions == null)
                return "no orders can be given";
            double areaNm = work.AreaNm > 0 ? work.AreaNm : Missions.AreaNm;
            switch (work.Kind)
            {
                case MissionKind.Patrol:
                    return missions.Patrol(group, work.Point, areaNm, work.Area?.ToList());
                case MissionKind.Hunt:
                    return missions.Hunt(group, work.Point, areaNm, work.Area?.ToList());
                case MissionKind.Escort:
                    return state.TaskForces.FirstOrDefault(t => t.Id == work.TargetId && t.Convoy != null && t.AtSea) is TaskForce convoy
                        ? missions.Escort(group, convoy) : "the convoy it escorted is in port or gone";
                case MissionKind.Follow:
                    return state.TaskForces.FirstOrDefault(t => t.Id == work.TargetId && t.AtSea) is TaskForce other
                        ? missions.Follow(group, other) : "the group it followed is in port or gone";
                case MissionKind.CoverLane:
                    return missions.CoverLane(group, work.SegmentId);
                // (The three new orders: its commander works within them too.)
                case MissionKind.GuardBase:
                    return state.Base(work.BaseId) is BaseDefinition guarded && state.OwnerOf(guarded.id) == group.SideId
                        ? missions.GuardBase(group, guarded) : "the base it guarded is lost";
                case MissionKind.CoverLanding:
                    return state.TaskForces.FirstOrDefault(t => t.Id == work.TargetId) is TaskForce landing && missions.LandingGroup(landing)
                        ? missions.CoverLanding(group, landing) : "the landing it covered is over";
                case MissionKind.ReturnToPort:
                    return state.Base(work.BaseId) is BaseDefinition port && state.OwnerOf(port.id) == group.SideId
                        ? missions.ReturnToPort(group, port) : "the port it was sent to is lost";
                // ((Rework G9) A landing of its fleet's: taken up again after a trip to port.)
                case MissionKind.Invade:
                    return state.Base(work.BaseId) is BaseDefinition invaded ? missions.Invade(group, invaded) : "the port it was to take is gone";
                // ((Rework G9-5) A beach landing handed down, the same.)
                case MissionKind.LandBeach:
                    return missions.LandBeach(group, work.CellId, work.Point);
                default:
                    return "its mission is over";
            }
        }

        // Its mission done or impossible: the player told once (the "needs orders" stop); meanwhile it holds where it is on a free hand.
        // (A mission done or impossible goes to the task force's superior.) Only the player's direct subordinates (CommandTree.
        // PlayerIsSuperior: every task force in F1) tell him and stop the fast-forward; one under another commander (F3's sector or fleet) waits
        // for that commander's next orders (AwaitsSuperior), the player not told.
        private void NeedsOrders(CommandTree tree, CommandNode node, TaskForce group, string why)
        {
            node.Work = null;
            node.FreeHand = true;
            node.HandedOverAt = group.Position;
            node.HomePortId = null;
            // ((Rework F4, traits.json "rigid": "won't change an impossible mission on its own: tells you, even under a sector commander, and takes
            // no new job from it") A Rigid commander always tells the player (NeedsOrders: its region gives it no job, RegionCommand.Available).)
            // ((Rework M1a) In Career a Rigid commander outside the player's post tells its own superior, not him.)
            if (!tree.PlayerIsSuperior(node) && (!CommanderTraits.Has(_state, node, "rigid") || !tree.Inside(node)))
            {
                node.AwaitsSuperior = true;
                // ((Rework M1a) The one who gives them (its sector's commander; a task group's superior is the player).)
                node.Doing = $"waiting for orders from {Commanders.Who(_state, tree.HandlerOf(node)) ?? "its superior"} ({why})";
                return;
            }
            node.Doing = $"waiting for your orders ({why})";
            if (node.NeedsOrders)
                return;
            node.NeedsOrders = true;
            _state.Tell(group.SideId, $"{group.Name} needs orders: {why}. {Commanders.TitleOr(_state, node, "Its commander")} holds where it is meanwhile, on a free hand.", MessageKind.Fleet,
                MessageLevel.Notice, group.Position, group.Id).Stops(FastForwardStop.CommanderNeedsOrders).Sent(group.Name);
        }

        // What it did, for its sitrep; told now as a routine line unless `quiet` (taking up its mission again is in the next sitrep). ((Rework
        // F4) Told with its commander's name; `stop`: a chase or break-off, which a Political commander makes a fast-forward stop (traits.json
        // "political": "its chases and break-offs stop the fast-forward", the Needs orders switch) and a notice.)
        private void Did(CommandNode node, TaskForce group, string what, bool quiet = false, bool stop = false)
        {
            node.Doing = what;
            if (quiet)
                return;
            // ((Rework M1a) In Career, never for a group outside the player's post: not his to be called for.)
            bool political = stop && CommanderTraits.Has(_state, node, "political") && _state.Command?.Inside(node) != false;
            SideMessage told = _state.Tell(group.SideId, $"{group.Name} ({Commanders.TitleOr(_state, node)}): {what}.", MessageKind.Fleet,
                political ? MessageLevel.Notice : MessageLevel.Routine, group.Position, group.Id).Sent(group.Name);
            if (political)
                told.Stops(FastForwardStop.CommanderNeedsOrders);
        }

        // ((Rework F4, traits.json "lone_wolf") No other group of ours at sea within CommanderTraits.LoneWolfNm.)
        private bool Alone(TaskForce group) =>
            !_state.TaskForces.Any(t => t != group && t.SideId == group.SideId && t.AtSea && t.Convoy == null && t.Ships.Count > 0
                                        && GeoPoint.DistanceNm(t.Position, group.Position) <= CommanderTraits.LoneWolfNm);

        // ((Rework F4, traits.json "concealment_expert": "on a free hand, its group opens the range from a stronger enemy surface group known
        // within 100 nm") As the carrier's stand-off, for a group on a free hand whose commander keeps out of sight.)
        private bool Conceal(SideView view, SideAiState ai, CommandNode node, TaskForce group)
        {
            if (!node.FreeHand || node.Work != null || !CommanderTraits.Has(_state, node, "concealment_expert"))
                return false;
            double own = Strength(group);
            KnownEnemy near = view.Enemies.Where(e => e.Kind == ContactKind.Surface && !KnownConvoy(e) && Fresh(view, e) && Strength(e) > own
                                                      && GeoPoint.DistanceNm(e.Position, group.Position) < CommanderTraits.ConcealNm)
                .OrderBy(e => GeoPoint.DistanceNm(e.Position, group.Position)).FirstOrDefault();
            if (near == null)
                return false;
            GeoPoint away = GeoPoint.Offset(near.Position, GeoPoint.BearingDeg(near.Position, group.Position), CommanderTraits.ConcealNm + StandOffMarginNm);
            if (!_orders.Nav.TrySnapToSea(away, out GeoPoint sea))
                return false;
            PutAway(group);
            Assign(ai, new CommandMoveTask { MoverId = group.Id, Point = sea, Why = "keeping out of sight" });
            // ((1.0.5, A1) One his side does not hold: why it turns away, as an intelligence report, said once per
            // group and enemy (FirstReport); not its name.)
            if (HeldBySide(view, near))
                Did(node, group, $"keeping out of sight of {EnemyName(view, near)}");
            else
            {
                Did(node, group, IntelConceal(_state, near.Position), quiet: !FirstReport(node, near.MoverId));
                node.Doing = $"keeping out of sight of {ReportedContact}";
            }
            return true;
        }

        // An enemy group as its side knows it: its name once identified, else "an enemy surface group" or "an enemy submarine".
        // ((1.0.5, A1) Identified as his side's contact has it, also in a truth view: NamedFor.)
        private string EnemyName(SideView view, KnownEnemy enemy) =>
            NamedFor(view, enemy) && _state.TaskForces.FirstOrDefault(t => t.Id == enemy.MoverId) is TaskForce known ? known.Name
            : enemy.Kind == ContactKind.Submarine ? "an enemy submarine" : "an enemy surface group";

        // --- Steering -------------------------------------------------------------------------------------------------

        // (Defaults by group type: ASW group subs first, SAG surface groups, carrier surface groups then bases.) The priorities it
        // goes by: the player's ranking, else its kind's. (Not settled, the conservative choices: a submarine group convoys first, a patrol or
        // other group as a surface group.)
        public static List<CommandPriority> Ranked(CampaignState state, IUnitCatalog catalog, CommandNode node, TaskForce group)
        {
            if (node?.Steering?.Priorities is List<CommandPriority> own && own.Count > 0)
                return own;
            return DefaultPriorities(group == null ? GroupKind.Other : KindOf(state, catalog, group), group != null && HasCarrier(catalog, group));
        }

        public static List<CommandPriority> DefaultPriorities(GroupKind kind, bool carrier)
        {
            if (carrier)
                return new List<CommandPriority> { CommandPriority.Surface, CommandPriority.Bases, CommandPriority.Lanes, CommandPriority.Submarines };
            return kind switch
            {
                GroupKind.Asw => new List<CommandPriority> { CommandPriority.Submarines, CommandPriority.Surface, CommandPriority.Lanes, CommandPriority.Bases },
                GroupKind.Submarine => new List<CommandPriority> { CommandPriority.Lanes, CommandPriority.Surface, CommandPriority.Submarines, CommandPriority.Bases },
                GroupKind.Capital => new List<CommandPriority> { CommandPriority.Surface, CommandPriority.Bases, CommandPriority.Lanes, CommandPriority.Submarines },
                _ => new List<CommandPriority> { CommandPriority.Surface, CommandPriority.Lanes, CommandPriority.Submarines, CommandPriority.Bases },
            };
        }

        // A carrier in it (a fleet carrier or an aviation cruiser: the Carrier and CVS roles).
        public static bool HasCarrier(IUnitCatalog catalog, TaskForce group) =>
            group.Ships.Any(s => catalog.Ship(s.UnitIni) is ShipSpec spec && (spec.HasRole("Carrier") || spec.HasRole("CVS")));

        // Its escorts (the doctrine's Escort role), for "keep N escorts on the carrier".
        public static int Escorts(CampaignState state, IUnitCatalog catalog, TaskForce group) =>
            group.Ships.Count(s => RoleOf(state, catalog, s) == ShipRole.Escort);

        // What it works within: its mission's area (a drawn one, or the box's corners round its point), round the group it escorts
        // or follows (its stance's reach), round its lane's stretch, or its free hand round where it was handed over.
        internal CommandBorder Border(CommandNode node, TaskForce group)
        {
            // ((Rework F4) Its commander's reach: their stance, a missile adherent's farther, AI/CommanderTraits.)
            double reach = CommanderTraits.ReachNm(_state, node);
            GroupMission work = node.Work;
            if (work == null)
                return new CommandBorder { Centre = node.HandedOverAt ?? group.Position, RadiusNm = CommandRules.FreeHandNm };
            switch (work.Kind)
            {
                case MissionKind.Patrol:
                case MissionKind.Hunt:
                    return DrawnAreas.Is(work) ? new CommandBorder { Area = work.Area.ToList(), Centre = work.Point }
                        : new CommandBorder { Centre = work.Point, RadiusNm = Missions.AreaOf(work) * Math.Sqrt(2) };
                case MissionKind.Escort:
                case MissionKind.Follow:
                case MissionKind.CoverLanding:
                    return new CommandBorder { Centre = group.Position, AroundId = work.TargetId, RadiusNm = reach };
                // (A guard's border: Missions.GuardNm round its base.)
                case MissionKind.GuardBase:
                    return new CommandBorder { Centre = _state.Base(work.BaseId) is BaseDefinition guarded ? _state.Position(guarded) : work.Point, RadiusNm = Missions.GuardNm };
                case MissionKind.CoverLane:
                    return new CommandBorder { Centre = _seaLanes?.Network.Segment(work.SegmentId)?.Mid ?? group.Position, RadiusNm = reach };
                default:
                    return new CommandBorder { Centre = group.Position, RadiusNm = reach };
            }
        }

        // Missions within which it chases (its area's or escort's threats; a landing it covers, a base it guards); not while it
        // rendezvous, merges, replenishes, takes a port, strikes a base or returns to port (those it carries out as given).
        private static bool Chases(GroupMission work) =>
            work == null || work.Kind is MissionKind.Patrol or MissionKind.Hunt or MissionKind.Escort or MissionKind.Follow or MissionKind.CoverLane
                or MissionKind.CoverLanding or MissionKind.GuardBase;

        // The enemy it goes for now, null: none (see the class's comment).
        internal KnownEnemy Target(SideView view, SideAiState ai, CommandNode node, TaskForce group)
        {
            // ((Audit L34) Never a landing group, as the regions' commanders never task one (RegionCommand.Fits).)
            if (!Chases(node.Work) || group.Rules == Rules.AvoidContact || Landing(group))
                return null;
            // ((1.0.5, A4) A capital group kept safe with a deck chases no surface group (a battleship group does, as before) and none
            // chases a submarine but a helicopter cruiser's off an escort or a cover (AlliedCapital.OnBoatHunt): it keeps its distance and fights
            // with its aircraft (AI/AlliedCapital).)
            bool safe = KeptSafe(node, group), shy = safe && SurfaceShy(group), noBoats = safe && !OnBoatHunt(group);
            if (shy && noBoats)
                return null;
            // ((A beaten allied group stands down like the enemy's) Beaten lately (Sim/Battles.StandDown: SideAiState.
            // Retreated), no chase for SideAiState.RetreatRespiteHours.)
            if (ai.Retreated.TryGetValue(group.Id, out DateTime beaten) && (_state.Now - beaten).TotalHours < SideAiState.RetreatRespiteHours)
                return null;
            Steering steering = node.Steering;
            bool carrier = HasCarrier(_catalog, group);
            if (carrier && Escorts(_state, _catalog, group) < steering.CarrierEscorts)
                return null;
            // ((Rework F4) Its commander's traits (AI/CommanderTraits): the stance it fights by, its reach and odds, how far it pursues, what it
            // may chase at all, its priorities and what weighs more.)
            double reach = CommanderTraits.ReachNm(_state, node), own = Strength(group), pursuit = CommanderTraits.PursuitNm(_state, node);
            bool asw = group.Ships.Any(s => AswShip(_catalog, s)), boats = Submarines(group), alone = Alone(group);
            List<CommandPriority> ranked = CommanderTraits.Ranked(_state, node, Ranked(_state, _catalog, node, group));
            CommandBorder border = Border(node, group);
            KnownEnemy best = null;
            double bestScore = 0;
            foreach (KnownEnemy e in view.Enemies.Where(e => (e.Kind == ContactKind.Surface || e.Kind == ContactKind.Submarine) && Fresh(view, e)))
            {
                CommandPriority category = e.Kind == ContactKind.Submarine ? CommandPriority.Submarines : KnownConvoy(e) ? CommandPriority.Lanes : CommandPriority.Surface;
                if (category == CommandPriority.Submarines && (!asw || boats || noBoats) || category != CommandPriority.Submarines && shy)
                    continue;
                if (carrier && steering.KeepCarrierBack && category != CommandPriority.Submarines)
                    continue;
                double nm = GeoPoint.DistanceNm(group.Position, e.Position), enemy = Strength(e);
                double within = category == CommandPriority.Lanes ? CommanderTraits.LaneReach(_state, node, boats, reach) : reach;
                bool opportune = CommanderTraits.Opportune(_state, node, own, enemy, nm);
                if (nm > within || border.Outside(_state, e.Position) > pursuit && !opportune
                    || steering.Limit != null && DrawnAreas.OutsideNm(steering.Limit, e.Position) > 0
                    || Evaded(group, e.MoverId) || InterceptTask.GaveUp(ai, _state, group.Id, e.MoverId)
                    // ((1.0.1 package 5, item 20: count what joins, never below even) The enemy and what would join him, last: the dearest test.
                    // What would join us there counted too.)
                    || !CommanderTraits.MayChase(_state, node, e) || !TakesOn(view, node, group, e, alone))
                    continue;
                double score = CommandRules.Weight(ranked, category) * CommanderTraits.TargetWeight(_state, _catalog, node, e, category) / (1 + nm / within);
                if (score > bestScore)
                {
                    best = e;
                    bestScore = score;
                }
            }
            return best;
        }

        // ("Don't commit the carrier: the carrier stays 150 nm or more from known enemy surface groups") A carrier group kept back with
        // an enemy surface group known within CommandRules.CarrierStandOffNm: its mission put away, it sails away from it to a little past that.
        private bool StandOff(SideView view, SideAiState ai, CommandNode node, TaskForce group)
        {
            // ((1.0.5, A4: kept safe, breaks off early) A carrier or battleship group on its commanders' work keeps
            // clear of enemy surface groups, the submarines his side holds and enemy air bases: AI/AlliedCapital. One on a mission of the
            // player's own: as before.)
            if (KeptSafe(node, group))
                return KeepClear(view, ai, node, group);
            if (!node.Steering.KeepCarrierBack || !HasCarrier(_catalog, group))
                return false;
            KnownEnemy near = view.Enemies.Where(e => e.Kind == ContactKind.Surface && !KnownConvoy(e) && Fresh(view, e))
                .OrderBy(e => GeoPoint.DistanceNm(e.Position, group.Position)).FirstOrDefault();
            double nm = near == null ? double.MaxValue : GeoPoint.DistanceNm(near.Position, group.Position);
            if (nm >= CommandRules.CarrierStandOffNm)
                return false;
            GeoPoint away = GeoPoint.Offset(near.Position, GeoPoint.BearingDeg(near.Position, group.Position), CommandRules.CarrierStandOffNm + StandOffMarginNm);
            if (!_orders.Nav.TrySnapToSea(away, out GeoPoint sea))
                return false;
            PutAway(group);
            Assign(ai, new CommandMoveTask { MoverId = group.Id, Point = sea, Why = "opening the range" });
            // ((1.0.5, A1) One his side does not hold: why it turns away, as an intelligence report, said once per
            // group and enemy (FirstReport), no name and no range. Held: the range only from his side's fresh contact (FreshContact), as
            // his map shows it.)
            if (HeldBySide(view, near))
                Did(node, group, !Knowledge.SensorsSweep(_state) ? $"opening the range from {EnemyName(view, near)} ({nm:0} nm off)"
                    : FreshContact(view, near) is Contact fresh ? $"opening the range from {EnemyName(view, near)} ({GeoPoint.DistanceNm(fresh.Position, group.Position):0} nm off)"
                    : $"opening the range from {EnemyName(view, near)}");
            else
            {
                Did(node, group, IntelStandOff(_state, near.Position), quiet: !FirstReport(node, near.MoverId));
                node.Doing = $"opening the range from {ReportedContact}";
            }
            return true;
        }

        // ((1.0.5, A1) His side's contact on `enemy` seen lately enough to place it (Locate's age, Fresh); null: none.)
        private Contact FreshContact(SideView view, KnownEnemy enemy) =>
            _state.IntelOf(view.SideId).Contacts.TryGetValue(enemy.MoverId, out Contact c) && (view.Now - c.LastSeen).TotalHours <= CampaignAI.LocateHours / Contact.MapFactor(c.Kind)
                ? c : null;

        // ((A1) His side holds a fresh contact on enemy `id` (as FreshContact; with no sensor sweep, always), so its place may be said.
        private bool HeldFresh(SideView view, int id) =>
            !Knowledge.SensorsSweep(_state)
            || _state.IntelOf(view.SideId).Contacts.TryGetValue(id, out Contact c) && (view.Now - c.LastSeen).TotalHours <= CampaignAI.LocateHours / Contact.MapFactor(c.Kind);

        // ((1.0.5, A2) On a patrol its sector gave it (RegionCommand.Stations).
        private static bool SectorPatrol(CommandNode node) => node.TaskedBy != 0 && PatrolStation(node.Job) != null;

        public const double StandOffMarginNm = 30;

        // (F1 brief: "a short sitrep line per Automatic TF in the message feed every 6 h, merged into one line per commander") Each automatic
        // task force's line: its stance and what it is doing, its fuel.
        private void Sitreps(CommandTree tree)
        {
            if (_state.Now < tree.NextSitrep)
                return;
            bool first = tree.NextSitrep == default;
            tree.NextSitrep = _state.Now.AddHours(CommandRules.SitrepHours);
            if (first)
                return;
            // ((Rework M1a) In Career, only those under the player's post: the rest report to their own superiors, not to him.)
            foreach (CommandNode node in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n) && tree.Inside(n)).OrderBy(n => n.Id))
            {
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == node.MoverId) is TaskForce group))
                    continue;
                string doing = node.Doing ?? (group.AtSea ? group.Mission != null ? "on its mission" : node.FreeHand ? "holding its area" : "at sea" : $"in {_state.Base(group.PortId)?.name}");
                // ((Rework F4: sitreps use names) Its commander named: "Sitrep, DESRON 15 (Capt. James Harlan, Hold): ...".)
                string who = Commanders.PersonOf(_state, node) is CommanderPerson person ? $"{Commanders.Title(_state, person)}, " : "";
                _state.Tell(group.SideId, $"Sitrep, {group.Name} ({who}{CommandRules.Describe(node.Steering.Stance)}): {doing}; fuel {Logistics.FuelLevel(group) * 100:0} %.",
                    MessageKind.Fleet, MessageLevel.Routine, group.Position, group.Id).Sent(group.Name);
            }
            // ((Rework F3-2) And each automatic fleet's, with its moves since the last: AI/RegionCommand.)
            FleetSitreps(tree);
        }
    }
}
