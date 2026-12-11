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
    // ((1.0.5, A3, rule 2: converge on it: groups, submarines and aircraft set
    // out from where they are, also across sector borders, timed to arrive in the same battle. An early one waits out of reach for the others.
    // Too weak even together: they shadow it and strike from the air instead of charging.) His side's AI commanders' converge, run in their
    // round after the sectors' jobs (CommandRegions), on the truth view (ViewFor):
    // - When: an enemy surface group or landing force (never a submarine, never a convoy) a sector wants intercepted (its intercept job) or
    //   guarded against (the first guard of a base it threatens), that no single group able to come can take on at even odds (the sector's
    //   intercept found none; ConvergeOdds for each alone). One enough: today's single intercept stays.
    // - Who (Able): up to Rhythm.AttackArmsMost arms, the nearest first, from the groups of every sector run by its AI commander (CommandTree
    //   .Automatic), across sector and fleet borders, at sea or fit to sail, that can be at him within Admiralty.GroupHelpHours (the helper's
    //   reach test): never one under the player's direct control, a landing group, a convoy, a group with a deck (a battleship group may be an arm since A4, never the shadow; a carrier's part is the
    //   air strike), one guarding a threatened base, covering a landing or working an operation phase, one beaten lately or broken off. A
    //   submarine may be one. A borrowed group keeps its own sector's job: it takes it up again when its part is over.
    // - Go or not (ConvergeOdds): only when together they are at even odds or better against him and what would join him (JoinsAt), counting
    //   what would join them (FriendsAt, which now counts a converge's coming arms for each of them).
    // - How (the game master's approach, Commander.Approach with `allied`): each arm holds Rhythm.HoldNm off him on its own bearing at least
    //   Rhythm.ArmsApartDeg from the others' where the sea allows; none goes inside contact range until all are on their rings, then each is
    //   released at the last plan that brings it to the contact by the slowest arm's time: one contact, one battle (each arm's order names him,
    //   so the battle's far rule takes every arm in its join area: Battles.FarChoiceOf, OwnOrder). The raid of his bases and carriers timed to
    //   the contact (AttackRaid with `allied`; flown by their own rules, BaseCommand.Strike). Not formed within Rhythm.ClosingMostHours, or an arm
    //   beaten, turned for port or unable to come so that the rest fall below even: called off, the others break off without going in.
    // - Too weak even together (Shadow): one group shadows him Rhythm.ShadowNm off (his contact range plus Rhythm.ShadowSlackNm) for up to
    //   Rhythm.ShadowHours, his side's sensors keeping him on the map and the bases' and carriers' strikes their spotter (their own rules);
    //   then relieved by another group or back to its station. Caught (he closes inside contact range or chases it), today's break-off.
    // - Told (the feed): formed, "<sector> (<who>): <n> groups converging on <enemy>."; called off, "<sector> (<who>): the attack on <enemy> is
    //   called off (<why>)."; a shadow, "<sector> (<who>): <group> to shadow <enemy>; too strong to engage."; outside his post in Career none
    //   (as the sectors' lines). Each arm's Doing: "converging on <enemy> with <the others>", an early one "holding off <enemy> for <group>",
    //   the shadow "shadowing <enemy>". <enemy> his side's name for it while it holds it, else "a reported contact <where>" (A1's rule; the
    //   line is each arm's one report of it).
    // - Kept (CommandTree.Memory's own RhythmState, its Attacks: a TimedAttack with its Sector, saved with the tree; its arms the tree's
    //   InterceptTasks with its AttackId), so it survives a save; an older save has none. Why there: the game master's approach reads exactly
    //   that record and those tasks, so the code is shared, not copied.
    internal sealed partial class Commander
    {
        // (A sector's enemies to converge on, gathered in its round (CommandRegion), seen to once the sectors are done.)
        private readonly List<(CommandNode Region, KnownEnemy Enemy)> _convergeWanted = new List<(CommandNode, KnownEnemy)>();

        // ((A3) By enemy id, what the last forming at him while a shadow held him saw (FormKey); not saved: after a load the
        // first round forms once more. Formings: the formings past that gate (hold points worked out, ways searched); WaySearches: the ways
        // searched (WayInside); both for the tests.)
        private readonly Dictionary<int, string> _formedAs = new Dictionary<int, string>();
        internal int Formings, WaySearches;

        // Who could come at him and how strong (each able group's id and strength), how strong he is with what would join him: a forming
        // changes only when this does.
        private string FormKey(SideView view, KnownEnemy enemy, List<(CommandNode Node, TaskForce Group)> able)
        {
            double own = able.Sum(x => Strength(x.Group));
            double against = Strength(enemy) + JoinsAt(view, enemy.Position, own, except: enemy.MoverId);
            return $"{string.Join(",", able.OrderBy(x => x.Group.Id).Select(x => $"{x.Group.Id}:{Strength(x.Group):0.#}"))}|{against:0.#}";
        }

        // (CommandRegion) An enemy its sector could give to none of its groups: one for the converge if a surface group (a landing force too),
        // never a submarine or a convoy.
        private void WantConverge(CommandNode region, KnownEnemy enemy)
        {
            if (ForPlayer && enemy?.Kind == ContactKind.Surface && !KnownConvoy(enemy))
                _convergeWanted.Add((region, enemy));
        }

        // A converge of his side's commanders under way on enemy `enemyId`: an attack (not a shadow) unless `shadows`.
        internal static TimedAttack ConvergeOn(SideAiState ai, int enemyId, bool shadows = false)
        {
            if (ai?.Rhythm == null)
                return null;
            foreach (TimedAttack a in ai.Rhythm.Attacks)
                if (a.Sector != 0 && a.Over == default && a.TaskForceId == enemyId && (shadows || !a.Shadowing))
                    return a;
            return null;
        }

        // ((FriendsAt) The other arms of `group`'s converge, wherever they are; null when it is none's.)
        private List<TaskForce> ArmsWith(TaskForce group)
        {
            if (!ForPlayer || !(_state.Command?.Memory is SideAiState ai) || !(ai.TaskOf(group.Id) is InterceptTask { AttackId: not 0, Shadow: false, Homeward: false } arm))
                return null;
            List<TaskForce> others = null;
            foreach (AiTask t in ai.Tasks)
                if (t is InterceptTask { Homeward: false } other && other.AttackId == arm.AttackId && other.MoverId != group.Id
                    && _state.TaskForces.FirstOrDefault(g => g.Id == other.MoverId) is TaskForce g2)
                    (others ??= new List<TaskForce>()).Add(g2);
            return others;
        }

        // The round's converges: those under way kept (KeepConverge), then one formed at each enemy the sectors asked for that has none.
        private void Converges(SideView fog, SideAiState ai, AiContext context, CommandTree tree)
        {
            if (!ForPlayer || context?.Rhythm == null || ai == null)
            {
                _convergeWanted.Clear();
                return;
            }
            // (The game master's geometry read through the rhythm for this pass alone: the player's commanders' instance keeps no rhythm of
            // its own, so none of the game master's other passes ever runs for them.)
            Rhythm keep = _rhythm;
            _rhythm = context.Rhythm;
            try
            {
                RhythmState r = ai.Rhythm;
                foreach (TimedAttack a in r.Attacks.Where(x => x.Sector != 0 && x.Over == default).ToList())
                    KeepConverge(fog, ai, context, tree, a);
                var asked = new HashSet<int>();
                foreach (var (region, enemy) in _convergeWanted)
                    if (asked.Add(enemy.MoverId) && ConvergeOn(ai, enemy.MoverId) == null && tree.Automatic(region))
                        FormConverge(ViewFor(fog, region), ai, context, tree, region, enemy);
                // ((1.0.5, B2 follow-up) Against a landing, the strong group besides the closest: AI/AlliedLandingDefence.)
                StrongToo(fog, ai, context, tree);
                // (Forgotten as the game master's attacks are, Rhythm.AmbushKeepHours after their end.)
                r.Attacks.RemoveAll(a => a.Sector != 0 && a.Over != default && (_state.Now - a.Over).TotalHours >= Rhythm.AmbushKeepHours);
            }
            finally
            {
                _rhythm = keep;
                _convergeWanted.Clear();
            }
        }

        // Every group able to be an arm or a shadow at `his` now, the nearest first (see the class).
        private List<(CommandNode Node, TaskForce Group)> Able(SideView view, SideAiState ai, AiContext context, CommandTree tree, TaskForce his)
        {
            var able = new List<(CommandNode Node, TaskForce Group)>();
            foreach (CommandNode sector in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.Automatic(n)).OrderBy(n => n.Id))
                foreach (var x in Run(tree, sector))
                    if (MayArm(view, ai, context, x.Node, x.Group, his))
                        able.Add(x);
            return able.OrderBy(x => GeoPoint.DistanceNm(x.Group.Position, his.Position)).ThenBy(x => x.Group.Id).ToList();
        }

        private bool MayArm(SideView view, SideAiState ai, AiContext context, CommandNode node, TaskForce group, TaskForce his)
        {
            // ((1.0.5, A4: battleship groups fight as before) A group with a deck (a carrier or helicopter cruiser) never an arm; a
            // battleship or battlecruiser group may be one, never the shadow (Shadow).)
            if (Landing(group) || !(Submarines(group) || Combatant(group)) || HasCarrier(_catalog, group) || node.NeedsOrders)
                return false;
            string job = node.Job;
            if (job != null && (job.StartsWith("guard:", StringComparison.Ordinal) || job.StartsWith("coverlanding:", StringComparison.Ordinal)
                                || job.StartsWith(OperationJob, StringComparison.Ordinal) || job.StartsWith(Admiralty.HandedJob, StringComparison.Ordinal)
                                || job.StartsWith(Admiralty.HelpJob, StringComparison.Ordinal) || job.StartsWith(Admiralty.ReinforceJob, StringComparison.Ordinal)
                                || job.StartsWith(InterceptJob, StringComparison.Ordinal) && job != $"{InterceptJob}{his.Id}"))
                return false;
            if (node.Work?.Kind is MissionKind.CoverLanding or MissionKind.Invade or MissionKind.LandBeach)
                return false;
            if (!(ai.TaskOf(group.Id) is null or CommandMoveTask { Cover: true }))
                return false;
            if (group.AtSea ? CommanderTraits.NeedsPort(context, node, group) != null : !AiTask.ReadyToSail(context, group))
                return false;
            if (ai.Retreated.TryGetValue(group.Id, out DateTime beaten) && (_state.Now - beaten).TotalHours < SideAiState.RetreatRespiteHours
                || node.BrokeOffAt != default && (_state.Now - node.BrokeOffAt).TotalHours < BrokeOffHours || InterceptTask.GaveUp(ai, _state, group.Id, his.Id))
                return false;
            // (The helper's reach: there within the day it may be lent for, Admiralty.GroupHelpHours, with ReachMargin for the way round.)
            return GeoPoint.DistanceNm(group.Position, his.Position) * ReachMargin <= Logistics.SpeedOf(group, _catalog) * Admiralty.GroupHelpHours && CanReach(view, group, his.Position);
        }

        // ((Rule 3) Whether `arms` together are at even odds or better (the sector's commander's: CommanderTraits.Accepts) against
        // `enemy` and what would join him there (JoinsAt), counting what would join them there besides themselves (FriendsAt); `able`: the
        // groups that could be arms, none of them counted unless it is one (a group that is not sent is no friend to count on).)
        private bool ConvergeOdds(SideView view, CommandNode region, KnownEnemy enemy, List<TaskForce> arms, IEnumerable<TaskForce> able = null)
        {
            double own = arms.Sum(Strength);
            double against = Strength(enemy) + JoinsAt(view, enemy.Position, own, except: enemy.MoverId);
            var apart = new HashSet<TaskForce>(arms);
            if (able != null)
                apart.UnionWith(able);
            double ours = own + FriendsAt(view, enemy.Position, null, against, besides: apart);
            return against <= 0 || CommanderTraits.Accepts(_state, region, ours, against);
        }

        // <enemy> as said: his side's name for it while it holds it (EnemyName), else "a reported contact" and, in a line, where (A1's rule).
        private string ConvergeName(SideView view, KnownEnemy enemy, bool line) =>
            HeldBySide(view, enemy) ? EnemyName(view, enemy) : line ? $"{ReportedContact} {IntelWhere(_state, enemy.Position)}" : ReportedContact;

        private static string Names(List<string> names) =>
            names.Count <= 1 ? names.FirstOrDefault() ?? "" : $"{string.Join(", ", names.Take(names.Count - 1))} and {names[names.Count - 1]}";

        // ((A3) `force`: said though the sector is outside his post in Career, a group of his post being drafted or let go.)
        private void SectorLine(CommandTree tree, CommandNode region, string text, GeoPoint? at, bool force = false)
        {
            if (force || tree.Inside(region))
                _state.Tell(_state.PlayerSideId, $"{region.Commander} ({Who(region)}): {text}", MessageKind.Fleet, MessageLevel.Routine, at).Sent(region.Commander);
        }

        // A converge formed at `enemy` (see the class), else a shadow when even three are too weak; nothing when one alone is enough.
        private void FormConverge(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode region, KnownEnemy enemy)
        {
            if (!(_state.TaskForces.FirstOrDefault(t => t.Id == enemy.MoverId) is TaskForce his) || !his.AtSea || his.Ships.Count == 0)
                return;
            List<(CommandNode Node, TaskForce Group)> able = Able(view, ai, context, tree, his);
            List<TaskForce> all = able.Select(x => x.Group).ToList();
            if (able.Count == 0)
                return;
            TimedAttack shadow = ConvergeOn(ai, his.Id, shadows: true);
            // ((A3: no path searches every round while a shadow holds; the campaign map must never chug) While a
            // shadow holds him, formed again only once the groups able to come or the odds have changed (FormKey: who, their strengths, his and
            // what would join him); in a round where nothing changed no hold point is worked out and no way searched (WayInside).)
            string key = FormKey(view, enemy, able);
            if (shadow != null && _formedAs.TryGetValue(his.Id, out string was) && was == key)
                return;
            _formedAs[his.Id] = key;
            Formings++;
            // ((A3: a single group from another sector is sent too) One alone enough: one of the enemy's own sector's, today's
            // single job (its sector gives it); else the nearest such group of another sector, sent alone as a converge of one arm (the same
            // approach and release, its line "<group> to intercept <enemy>").
            // ((A3: an unattended enemy) Only when a group of its own sector is on him already (his intercept, or the guard
            // of a base he threatens) does the sector see to him: a group of its own that would do alone but that its sector did not send (by its
            // own commander's odds, say) is asked as a foreign one is.)
            var single = able.FirstOrDefault(x => ConvergeOdds(view, region, enemy, new List<TaskForce> { x.Group }, all));
            if (single.Group != null && tree.Children(region).Any(n => n.TaskedBy == region.Id && (n.Job == $"{InterceptJob}{his.Id}"
                                             || n.Job?.StartsWith("guard:", StringComparison.Ordinal) == true && n.Work?.BaseId is string guarded && _state.Base(guarded) is BaseDefinition b
                                                && GeoPoint.DistanceNm(At(b), his.Position) <= GuardThreatNm)))
                return;
            var arms = new List<(CommandNode Node, TaskForce Group, InterceptTask Chase)>();
            var bearings = new List<double>();
            bool even = false, alone = false;
            // (A group refused a hold point once this forming is not asked again.)
            var refusedIds = new HashSet<int>();
            bool Try(IEnumerable<(CommandNode Node, TaskForce Group)> asked, int least = 1)
            {
                int refused = 0;
                foreach (var x in asked)
                {
                    if (arms.Count >= Rhythm.AttackArmsMost || refused >= Rhythm.AttackArmsMost)
                        break;
                    if (refusedIds.Contains(x.Group.Id))
                        continue;
                    var chase = new InterceptTask { MoverId = x.Group.Id, TargetId = his.Id, Why = "converging on the enemy" };
                    // ((A3) Nor one whose way to its hold point runs inside his contact range (a strait beside him, say):
                    // refused as one with no hold point, the next able group asked.)
                    if (_rhythm.Hold(his, x.Group, chase, bearings, allied: true) == null || WayInside(x.Group, chase.HoldAt.Value, his))
                    {
                        refused++;
                        refusedIds.Add(x.Group.Id);
                        continue;
                    }
                    bearings.Add(chase.HoldBearing.Value);
                    arms.Add((x.Node, x.Group, chase));
                    if (arms.Count >= least && ConvergeOdds(view, region, enemy, arms.Select(a => a.Group).ToList(), all))
                        return true;
                }
                return false;
            }
            if (single.Group != null)
                even = Try(able.Where(y => ConvergeOdds(view, region, enemy, new List<TaskForce> { y.Group }, all)).ToList());
            // ((A3: a refused single sends nothing) None of those that would do alone could be sent (no hold point, or a way
            // inside his ring): the converge of several asked as with no single, then the shadow.)
            if (!even)
            {
                arms.Clear();
                bearings.Clear();
                even = Try(able);
            }
            // ((1.0.5, B2 follow-up: "2. Add a strong group too"; AlliedLandingDefence.StrongAgainst) The closest unable to reach even odds without
            // it, on a landing on a base of his side: its strong group first, then the nearest one after another until together at even odds, at
            // least one of them beside it, Rhythm.AttackArmsMost in all, timed together. Otherwise the strong group goes besides them on its own
            // (StrongToo).)
            if (!even && StrongGroupToo && LandingsOnUs(view).ContainsKey(his.Id) && StrongAgainst(_rhythm, able, his) is var strong && strong.Group != null)
            {
                arms.Clear();
                bearings.Clear();
                refusedIds.Clear();
                even = Try(new[] { strong }.Concat(able.Where(y => y.Group != strong.Group)).ToList(), least: 2) && arms[0].Group == strong.Group;
            }
            if (!even)
                arms.Clear();
            alone = arms.Count == 1;
            if (!even)
            {
                if (shadow == null)
                    Shadow(view, ai, tree, region, his, enemy, able, null);
                return;
            }
            if (shadow != null)
                EndConverge(ai, shadow, "a converge formed");
            RhythmState r = ai.Rhythm;
            var made = new TimedAttack
            {
                Id = ++r.AttacksMade, TaskForceId = his.Id, LeadHullId = his.Ships[0].Id, FormedAt = _state.Now, Region = Rhythm.RegionKey(_state, his.Position), Sector = region.Id,
                Raid = _rhythm.RaidToBeHad(view.SideId, ai, his),
            };
            made.HullIds.AddRange(his.Ships.Select(h => h.Id));
            r.Attacks.Add(made);
            var sent = new List<(CommandNode Node, TaskForce Group)>();
            foreach (var arm in arms)
            {
                arm.Chase.AttackId = made.Id;
                PutAway(arm.Group);
                if (!Assign(ai, arm.Chase))
                    continue;
                made.ArmIds.Add(arm.Group.Id);
                sent.Add((arm.Node, arm.Group));
            }
            if (sent.Count < (alone ? 1 : 2) || !ConvergeOdds(view, region, enemy, sent.Select(x => x.Group).ToList(), all))
            {
                EndConverge(ai, made, "not formed");
                return;
            }
            _formedAs.Remove(his.Id);
            // ((1.0.5, B2: "1. Go in at once") Formed on a landing already holding off the base: its arms go in as soon as they exist.)
            if (GoInAtOnce(view, ai, tree, region, made, his, enemy))
                return;
            bool held = HeldBySide(view, enemy);
            string name = ConvergeName(view, enemy, line: true);
            // ((A3: no group inside his post drafted with no line to him) Outside his post, a line all the same naming
            // each group of his post drafted.)
            List<(CommandNode Node, TaskForce Group)> mine = sent.Where(x => tree.Inside(x.Node)).ToList();
            bool told = tree.Inside(region) || mine.Count > 0;
            if (tree.Inside(region))
                SectorLine(tree, region, sent.Count == 1 ? $"{sent[0].Group.Name} to intercept {name}." : $"{sent.Count} groups converging on {name}.", held ? his.Position : (GeoPoint?)null);
            else
                foreach (var x in mine)
                {
                    List<string> others = sent.Where(y => y.Group != x.Group).Select(y => y.Group.Name).ToList();
                    SectorLine(tree, region, others.Count == 0 ? $"{x.Group.Name} to intercept {name}." : $"{x.Group.Name} to converge on {name} with {Names(others)}.",
                        held ? his.Position : (GeoPoint?)null, force: true);
                }
            // ((A1's rule) The line is each arm's one report of an enemy his side does not hold: FirstReport.)
            if (told && !held)
                foreach (var x in sent)
                    FirstReport(x.Node, enemy.MoverId);
            ConvergeDoings(view, made, his, enemy, ai, tree);
        }

        // ((Rule 5) A shadow at `his` from `able` (the nearest that has a shadow point), told; `record`: the shadow it relieves (null:
        // a new one). False: none could.
        private bool Shadow(SideView view, SideAiState ai, CommandTree tree, CommandNode region, TaskForce his, KnownEnemy enemy, List<(CommandNode Node, TaskForce Group)> able,
                            TimedAttack record)
        {
            foreach (var x in able.Where(y => !y.Group.Ships.Any(s => BattleImportance.IsCapital(_catalog, s))))
            {
                var s = new InterceptTask { MoverId = x.Group.Id, TargetId = his.Id, Why = "shadowing the enemy", Shadow = true, ShadowUntil = _state.Now.AddHours(Rhythm.ShadowHours) };
                // ((A3) Nor one whose way to its shadow point runs inside his contact range.)
                if (_rhythm.ShadowPoint(his, x.Group, s, allied: true) == null || WayInside(x.Group, s.HoldAt.Value, his))
                    continue;
                bool fresh = record == null;
                record ??= new TimedAttack
                {
                    Id = ++ai.Rhythm.AttacksMade, TaskForceId = his.Id, LeadHullId = his.Ships[0].Id, FormedAt = _state.Now, Region = Rhythm.RegionKey(_state, his.Position),
                    Sector = region.Id, Shadowing = true,
                };
                s.AttackId = record.Id;
                PutAway(x.Group);
                if (!Assign(ai, s))
                {
                    if (fresh)
                        record = null;
                    continue;
                }
                if (fresh)
                {
                    record.HullIds.AddRange(his.Ships.Select(h => h.Id));
                    ai.Rhythm.Attacks.Add(record);
                }
                record.ArmIds.Add(x.Group.Id);
                x.Node.Doing = $"shadowing {ConvergeName(view, enemy, line: false)}";
                bool held = HeldBySide(view, enemy);
                // ((A3: "too strong to engage" is a strength tell; A1's rule: no name, class, strength or exact place of an
                // enemy his side does not hold) Held: the reason said; not held: the reported contact and where, no reason.)
                if (tree.Inside(region) || tree.Inside(x.Node))
                {
                    SectorLine(tree, region, held ? $"{x.Group.Name} to shadow {ConvergeName(view, enemy, line: true)}; too strong to engage."
                        : $"{x.Group.Name} to shadow {ConvergeName(view, enemy, line: true)}.", held ? his.Position : (GeoPoint?)null, force: true);
                    if (!held)
                        FirstReport(x.Node, enemy.MoverId);
                }
                return true;
            }
            return false;
        }

        // Its arms' tasks (an attack's, or a shadow's) still under way.
        private static List<InterceptTask> ConvergeTasks(SideAiState ai, TimedAttack a) =>
            ai.Tasks.OfType<InterceptTask>().Where(t => t.AttackId == a.Id && !t.Homeward).ToList();

        // Over now, nothing said: its arms' tasks dropped where they are (their commanders take up their work again).
        private void EndConverge(SideAiState ai, TimedAttack a, string why)
        {
            foreach (InterceptTask t in ConvergeTasks(ai, a))
            {
                ai.Tasks.Remove(t);
                if (_state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce group)
                    Drop(group);
            }
            a.Over = _state.Now;
            a.Why = why;
        }

        // ((Rule 4: the others break off without going in) Called off: its arms' tasks dropped, none sent after him again for
        // InterceptTask.ChaseRespiteHours (GaveUpChase: no converge formed again at once with them), told.
        private void CallOff(SideView view, SideAiState ai, CommandTree tree, CommandNode region, TimedAttack a, KnownEnemy enemy, string why)
        {
            string name = ConvergeName(view, enemy, line: false);
            bool his = false;
            foreach (InterceptTask t in ConvergeTasks(ai, a))
            {
                his |= tree.NodeOf(t.MoverId) is CommandNode mine && tree.Inside(mine);
                ai.Tasks.Remove(t);
                ai.GaveUpChase[InterceptTask.ChaseKey(t.MoverId, a.TaskForceId)] = _state.Now;
                if (_state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId) is TaskForce group)
                    Drop(group);
                if (tree.NodeOf(t.MoverId) is CommandNode node)
                    node.Doing = $"broke off: the attack on {name} called off";
                if (!a.Left.Contains(t.MoverId))
                    a.Left.Add(t.MoverId);
            }
            a.Over = _state.Now;
            a.Why = why;
            // ((A3) No fresh place of an enemy his side does not hold: "the reported contact", the one it formed on.)
            bool held = HeldBySide(view, enemy);
            // ((1.0.5, B3) Formed and called off in the same round (GoInAtOnce at its forming): nothing was said of it, so
            // nothing now.)
            if (a.FormedAt != _state.Now)
                SectorLine(tree, region, $"the attack on {(held ? EnemyName(view, enemy) : "the reported contact")} is called off ({why}).", held ? enemy.Position : (GeoPoint?)null, force: his);
        }

        // A converge under way, at a round (see the class).
        private void KeepConverge(SideView fog, SideAiState ai, AiContext context, CommandTree tree, TimedAttack a)
        {
            CommandNode region = tree.Node(a.Sector);
            TaskForce his = Rhythm.Recorded(_state, a.TaskForceId, a.LeadHullId);
            SideView view = region != null ? ViewFor(fog, region) : fog;
            KnownEnemy enemy = his == null ? null : view.Enemies.FirstOrDefault(e => e.MoverId == his.Id);
            if (region == null || !tree.Automatic(region) || his == null || his.Ships.Count == 0 || !his.AtSea || enemy == null)
            {
                EndConverge(ai, a, his == null || his.Ships.Count == 0 ? "his group was sunk" : !his.AtSea ? "he entered port" : "no longer its commander's");
                return;
            }
            a.TaskForceId = his.Id;
            if (a.Shadowing)
            {
                KeepShadow(view, ai, context, tree, region, a, his, enemy);
                return;
            }
            // (Who has gone, and why: beaten, turned for port, or its task dropped (taken under his direct control, sunk).)
            string why = null;
            foreach (int id in a.ArmIds.Where(id => !a.Left.Contains(id)).ToList())
            {
                TaskForce group = _state.TaskForces.FirstOrDefault(t => t.Id == id);
                AiTask task = group == null ? null : ai.TaskOf(id);
                string gone;
                if (group == null || group.Ships.Count == 0)
                    gone = "an arm was sunk";
                // ((A3) Kept out of a battle by him.)
                else if (a.StoodOut.Contains(id))
                    gone = $"{group.Name} left the attack";
                else if (ai.Retreated.TryGetValue(id, out DateTime beaten) && beaten >= a.FormedAt)
                    gone = $"{group.Name} was beaten";
                else if (task is InterceptTask { Homeward: false } arm && arm.AttackId == a.Id)
                {
                    if (!group.AtSea || !(tree.NodeOf(id) is CommandNode node) || CommanderTraits.NeedsPort(context, node, group) == null)
                        continue;
                    ai.Tasks.Remove(arm);
                    Drop(group);
                    gone = $"{group.Name} turned for port";
                }
                // (Released, its chase over: its part done.)
                else if (a.ReleasedAt != default && !(task is ReturnTask || task is InterceptTask { Homeward: true }))
                    gone = null;
                else
                    gone = task is ReturnTask || task is InterceptTask { Homeward: true } ? $"{group.Name} turned for port" : $"{group.Name} left the attack";
                a.Left.Add(id);
                why ??= gone;
            }
            if (why != null && Broken(view, ai, tree, region, a, enemy, why))
                return;
            // ((1.0.5, B2: go in at once) A landing already holding off the base: its arms go in now.)
            if (GoInAtOnce(view, ai, tree, region, a, his, enemy))
                return;
            if (a.ReleasedAt == default)
            {
                if ((_state.Now - a.FormedAt).TotalHours >= Rhythm.ClosingMostHours - 1e-9)
                {
                    CallOff(view, ai, tree, region, a, enemy, "it could not form within 24 h");
                    return;
                }
                int left = a.Left.Count;
                Approach(ai, a, his, allied: true);
                if (a.Left.Count > left)
                {
                    string late = _state.TaskForces.FirstOrDefault(t => t.Id == a.Left[left])?.Name;
                    if (Broken(view, ai, tree, region, a, enemy, $"{late ?? "an arm"} could not join in time"))
                        return;
                }
            }
            AttackRaid(view, ai, a, his, allied: true);
            if (ConvergeTasks(ai, a).Count == 0)
            {
                a.Over = _state.Now;
                a.Why = a.ReleasedAt != default ? "its arms went in" : "no arm left";
                return;
            }
            ConvergeDoings(view, a, his, enemy, ai, tree);
        }

        // After an arm has gone (`why`): called off when no arm is left to go in or the rest are below even (true); else it goes on.
        private bool Broken(SideView view, SideAiState ai, CommandTree tree, CommandNode region, TimedAttack a, KnownEnemy enemy, string why)
        {
            List<TaskForce> rest = ConvergeTasks(ai, a).Select(t => _state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId)).Where(g => g != null).ToList();
            // (Its arms gone never counted as friends: they are leaving, or he kept them out.)
            List<TaskForce> former = a.ArmIds.Select(id => _state.TaskForces.FirstOrDefault(g => g.Id == id)).Where(g => g != null).ToList();
            if (rest.Count > 0 && ConvergeOdds(view, region, enemy, rest, former))
                return false;
            if (rest.Count == 0 && a.ReleasedAt != default)
            {
                a.Over = _state.Now;
                a.Why = why;
            }
            else
                CallOff(view, ai, tree, region, a, enemy, why);
            return true;
        }

        // ((1.0.5, B2: go in at once: once the landing holds off the base, the groups already on their
        // way stop waiting and sail in from where they are, provided those groups together are at even odds; below that they stay out and the
        // aircraft strike; a test sent the nearer group in alone and lost the base, so: at once, arriving together: the groups
        // skip their waiting positions and sail straight at it, the nearer ones timing their run so that all arrive in the same battle as the
        // farthest) A converge not yet released on an enemy landing on a base of his side (LandingsOnUs) whose capture clock runs (Invasions.Holds:
        // its hold begun), its arms together passing ConvergeOdds as A3 counts them (else nothing changes: they keep off, the strikes fly): no
        // more rings and no 24 h forming; the contact reckoned now as Approach reckons it once all are on their rings, but from where each arm is
        // (Rhythm.ClosingHours: the slowest arm's run in), and each arm released by Approach's own rule (at the last plan that brings it to the
        // contact by then); one not yet due holds where it is (its HoldAt its own place) until it is. Its later rounds (released, arms still
        // waiting): the same release rule against that contact, whatever the hold does since.
        // ((1.0.5, B2: only groups in time) Before the release, an arm whose own closing
        // time (Rhythm.ClosingHours) does not end before the base falls (Invasions.HoursToGo from the hold's start) is let go as Approach lets an
        // arm go (LeaveConverge: it takes up its own work again) and not sent after him again for InterceptTask.ChaseRespiteHours (GaveUpChase,
        // so the next forming does not draft it as a shadow); then Broken, with Approach's own reason "<group> could not join in time": the rest
        // below even, the attack is called off (nobody waits beside a falling base; the strikes fly by their own rules), else the contact and the
        // release are reckoned over the rest. True: called off.
        internal static bool OnlyInTime = true;

        private bool GoInAtOnce(SideView view, SideAiState ai, CommandTree tree, CommandNode region, TimedAttack a, TaskForce his, KnownEnemy enemy)
        {
            if (a.Shadowing || _invasions == null || _rhythm == null || !LandingsOnUs(view).ContainsKey(his.Id))
                return false;
            List<InterceptTask> arms = ConvergeTasks(ai, a);
            List<InterceptTask> waiting = arms.Where(t => t.Released == default).ToList();
            if (waiting.Count == 0)
                return false;
            TaskForce GroupOfArm(InterceptTask t) => _state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId);
            if (a.ReleasedAt == default)
            {
                var hold = _invasions.Holds().FirstOrDefault(h => h.TaskForce.Id == his.Id);
                if (hold.TaskForce == null)
                    return false;
                if (OnlyInTime)
                {
                    double toGo = Invasions.HoursToGo(hold.Since, _state.Now);
                    string late = null;
                    foreach (InterceptTask arm in waiting)
                        if (GroupOfArm(arm) is TaskForce g && _rhythm.ClosingHours(g, his) > toGo)
                        {
                            LeaveConverge(ai, a, arm);
                            ai.GaveUpChase[InterceptTask.ChaseKey(arm.MoverId, his.Id)] = _state.Now;
                            late ??= g.Name;
                        }
                    if (late != null)
                    {
                        if (Broken(view, ai, tree, region, a, enemy, $"{late} could not join in time"))
                            return true;
                        arms = ConvergeTasks(ai, a);
                        waiting = arms.Where(t => t.Released == default).ToList();
                        if (waiting.Count == 0)
                            return false;
                    }
                }
                List<TaskForce> groups = arms.Select(GroupOfArm).Where(g => g != null).ToList();
                List<TaskForce> former = a.ArmIds.Select(id => _state.TaskForces.FirstOrDefault(g => g.Id == id)).Where(g => g != null).ToList();
                if (groups.Count == 0 || !ConvergeOdds(view, region, enemy, groups, former))
                    return false;
                a.ContactDue = _state.Now.AddHours(waiting.Select(GroupOfArm).Where(g => g != null).Select(g => _rhythm.ClosingHours(g, his)).DefaultIfEmpty(0).Max());
            }
            else if (a.ContactDue == default)
                return false;
            foreach (InterceptTask arm in waiting)
            {
                if (!(GroupOfArm(arm) is TaskForce group))
                    continue;
                if (_state.Now.AddHours(CampaignAI.PlanEveryHours + _rhythm.ClosingHours(group, his)) > a.ContactDue.AddHours(CampaignAI.PlanEveryHours / 2))
                {
                    arm.Released = _state.Now;
                    arm.HoldAt = null;
                    arm.HoldBearing = null;
                    arm.AimedAt = null;
                    Drop(group);
                    if (a.ReleasedAt == default)
                        a.ReleasedAt = _state.Now;
                }
                else if (!(arm.HoldAt is GeoPoint at) || GeoPoint.DistanceNm(at, group.Position) > StationTask.ArrivedNm)
                {
                    arm.HoldAt = group.Position;
                    arm.AimedAt = null;
                    group.Route.Clear();
                }
            }
            return false;
        }

        // Each arm's Doing (see the class).
        private void ConvergeDoings(SideView view, TimedAttack a, TaskForce his, KnownEnemy enemy, SideAiState ai, CommandTree tree)
        {
            string name = ConvergeName(view, enemy, line: false);
            var live = ConvergeTasks(ai, a).Select(t => (Task: t, Group: _state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId), Node: tree.NodeOf(t.MoverId)))
                .Where(x => x.Group != null && x.Node != null).ToList();
            bool On((InterceptTask Task, TaskForce Group, CommandNode Node) x) =>
                x.Task.Released == default && x.Task.HoldAt != null && x.Group.AtSea && _rhythm.OnRing(his, x.Group, x.Task);
            foreach (var x in live)
            {
                List<string> others = live.Where(y => y.Group != x.Group).Select(y => y.Group.Name).ToList();
                List<string> awaited = a.ReleasedAt == default ? live.Where(y => y.Group != x.Group && !On(y)).Select(y => y.Group.Name).ToList() : new List<string>();
                x.Node.Doing = On(x) && awaited.Count > 0 ? $"holding off {name} for {Names(awaited)}"
                    : others.Count > 0 ? $"converging on {name} with {Names(others)}" : a.ArmIds.Count == 1 ? $"intercepting {name}" : $"converging on {name}";
            }
        }

        // ((Rule 5) The shadow at a round: moved with him; after Rhythm.ShadowHours relieved by another group (told) or back to its
        // work; over once a group of ours takes him on alone (his intercept given) or its shadow is gone (caught and broken off, sunk).
        private void KeepShadow(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode region, TimedAttack a, TaskForce his, KnownEnemy enemy)
        {
            InterceptTask s = ConvergeTasks(ai, a).FirstOrDefault(t => t.Shadow);
            TaskForce group = s == null ? null : _state.TaskForces.FirstOrDefault(t => t.Id == s.MoverId);
            void Done(string why)
            {
                if (s != null)
                {
                    ai.Tasks.Remove(s);
                    ai.GaveUpChase[InterceptTask.ChaseKey(s.MoverId, his.Id)] = _state.Now;
                    if (group != null)
                    {
                        Drop(group);
                        SailClear(ai, tree, group, his, ConvergeName(view, enemy, line: false));
                    }
                }
                a.Over = _state.Now;
                a.Why = why;
            }
            if (group == null)
            {
                Done("its shadow is gone");
                return;
            }
            if (tree.Nodes.Any(n => n.Job == $"{InterceptJob}{his.Id}"))
            {
                Done("a group takes him on");
                return;
            }
            if (_state.Now >= s.ShadowUntil)
            {
                ai.Tasks.Remove(s);
                ai.GaveUpChase[InterceptTask.ChaseKey(group.Id, his.Id)] = _state.Now;
                Drop(group);
                SailClear(ai, tree, group, his, ConvergeName(view, enemy, line: false));
                a.Left.Add(group.Id);
                if (!Shadow(view, ai, tree, region, his, enemy, Able(view, ai, context, tree, his).Where(x => x.Group != group).ToList(), a))
                {
                    a.Over = _state.Now;
                    a.Why = "no relief";
                }
                return;
            }
            if (_rhythm.ShadowPoint(his, group, s, allied: true) == null)
            {
                Done("no shadow point");
                return;
            }
            if (tree.NodeOf(group.Id) is CommandNode node)
                node.Doing = $"shadowing {ConvergeName(view, enemy, line: false)}";
        }

        // ((A3) Whether `group`'s way by sea to `to` (NavGrid.FindPath: one search, a straight leg in plain sight next to
        // nothing) runs inside `his` contact range now (the pair's planning ring, Rhythm.HoldNm less its slack); true with no way at all.
        // Asked only as an arm is picked (FormConverge: at most 2 x Rhythm.AttackArmsMost a forming), never again while it holds.)
        private bool WayInside(TaskForce group, GeoPoint to, TaskForce his)
        {
            if (_orders?.Nav == null)
                return false;
            GeoPoint from = group.AtSea || _state.Base(group.PortId) is not BaseDefinition port ? group.Position : _state.Position(port);
            WaySearches++;
            if (!(_orders.Nav.FindPath(from, to) is List<GeoPoint> way))
                return true;
            double ring = _rhythm.HoldNm(his, group, his.Position) - Rhythm.HoldSlackNm;
            for (int i = 1; i < way.Count; i++)
                if (Cast.SegmentNm(his.Position, way[i - 1], way[i]) < ring)
                    return true;
            return false;
        }

        // ((A3: a shadow released must not sail home through the enemy) A shadow let go (relieved, its hours out, its
        // reason gone) whose straight way to its work would pass inside his contact range: led round him first, on the circle of his contact
        // range plus Rhythm.HoldSlackNm (the hold ring's slack), in steps of Rhythm.RingStepDeg (a chord of that circle stays outside the
        // range) toward its work, until the way on from there is clear; then its commander takes up its work (a CommandMoveTask, done when
        // there). No work, or the way clear already: nothing.
        private void SailClear(SideAiState ai, CommandTree tree, TaskForce group, TaskForce his, string name)
        {
            if (!group.AtSea || !(tree.NodeOf(group.Id) is CommandNode node) || !(node.Work?.Point is GeoPoint to) || to.Equals(default(GeoPoint)))
                return;
            double ring = _rhythm.ShadowNm(his, group, his.Position) - Rhythm.ShadowSlackNm;
            if (Cast.SegmentNm(his.Position, group.Position, to) >= ring)
                return;
            // ((A3) Its work itself inside his range: led round to the circle's point toward it, never the last leg into it;
            // it holds there until that point is clear (HoldingClear).)
            bool inside = GeoPoint.DistanceNm(his.Position, to) < ring;
            double from = GeoPoint.BearingDeg(his.Position, group.Position), toward = GeoPoint.BearingDeg(his.Position, to);
            double turn = ((toward - from) % 360 + 540) % 360 - 180, radius = ring + Rhythm.HoldSlackNm;
            var points = new List<GeoPoint>();
            for (double step = Rhythm.RingStepDeg; ; step += Rhythm.RingStepDeg)
            {
                GeoPoint p = GeoPoint.Offset(his.Position, from + Math.Sign(turn) * Math.Min(step, Math.Abs(turn)), radius);
                points.Add(p);
                if (step >= Math.Abs(turn) || !inside && Cast.SegmentNm(his.Position, p, to) >= ring)
                    break;
            }
            group.Route.Clear();
            group.DestinationPortId = null;
            foreach (GeoPoint p in points)
                if (_orders.SetCourse(group, p, append: true) != null)
                {
                    group.Route.Clear();
                    return;
                }
            if (Assign(ai, new CommandMoveTask { MoverId = group.Id, Point = points[points.Count - 1], Why = $"opening the range from {name}", Ordered = true, Clearing = true }))
                node.Doing = $"opening the range from {name}";
        }

        // ((A3: do not sail the last leg into it) A shadow let go whose work lies inside the range of the enemy it shadowed
        // (its record kept, Rhythm.AmbushKeepHours after its end): it holds where it is, outside that range (SailClear brought it to its circle),
        // until its work is clear; its Doing says so (CommandOne, before it takes up its work). False: it goes to its work.
        private bool HoldingClear(SideView view, SideAiState ai, AiContext context, CommandNode node, TaskForce group)
        {
            if (!ForPlayer || ai?.Rhythm == null || !group.AtSea || !(node.Work?.Point is GeoPoint to) || to.Equals(default(GeoPoint)) || !(context?.Rhythm is Rhythm rhythm))
                return false;
            foreach (TimedAttack a in ai.Rhythm.Attacks)
            {
                if (a.Sector == 0 || !a.Shadowing || !a.ArmIds.Contains(group.Id) || a.Over == default && !a.Left.Contains(group.Id))
                    continue;
                TaskForce his = Rhythm.Recorded(_state, a.TaskForceId, a.LeadHullId);
                if (his == null || !his.AtSea || his.Ships.Count == 0 || GeoPoint.DistanceNm(his.Position, to) >= rhythm.ShadowNm(his, group, his.Position) - Rhythm.ShadowSlackNm)
                    continue;
                KnownEnemy enemy = view.Enemies.FirstOrDefault(e => e.MoverId == his.Id);
                node.Doing = $"holding outside the range of {(enemy != null ? ConvergeName(view, enemy, line: false) : ReportedContact)} until its work is clear";
                return true;
            }
            return false;
        }

        // ((Rule 5: a shadow never lets itself be caught: if the enemy turns on it, today's break-off rules apply) Whether `group`'s
        // task is a shadow of a converge holding off: outside his contact range (Rhythm.ShadowNm less its slack) and not chased by him. Then the
        // odds' break-off (BreakOff) leaves it be.
        private bool ShadowHolding(AiContext context, TaskForce group, AiTask task)
        {
            if (!ForPlayer || !(task is InterceptTask { Shadow: true, Homeward: false, AttackId: not 0 } s) || !(context?.Rhythm is Rhythm rhythm)
                || !(_state.TaskForces.FirstOrDefault(t => t.Id == s.TargetId) is TaskForce his) || !his.AtSea)
                return false;
            if (_state.AiSides.TryGetValue(his.SideId, out SideAiState theirs) && theirs.TaskOf(his.Id) is InterceptTask { Homeward: false } chase && chase.TargetId == group.Id)
                return false;
            return GeoPoint.DistanceNm(group.Position, his.Position) >= rhythm.ShadowNm(his, group, his.Position) - Rhythm.ShadowSlackNm;
        }

        // ((Rule 4; BaseCommand.Strike) A converge's raid due on enemy `enemyId` now: the attack whose timing (AttackRaid) says its
        // bombers take off at this plan or later; null: none.
        internal TimedAttack ConvergeRaidDue(SideAiState ai, int enemyId)
        {
            if (!ForPlayer || ai?.Rhythm == null)
                return null;
            foreach (TimedAttack a in ai.Rhythm.Attacks)
                if (a.Sector != 0 && !a.Shadowing && a.Over == default && a.TaskForceId == enemyId && a.Raid && a.RaidFlown == default && a.RaidDue != default
                    && _state.Now.AddHours(CampaignAI.PlanEveryHours / 2) > a.RaidDue)
                    return a;
            return null;
        }
    }
}
