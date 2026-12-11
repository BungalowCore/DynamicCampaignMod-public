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
    // (1.0.1 package 5, item 20: count what joins, never below even) The odds the player's side's AI-run groups fight at
    // (his task forces on Automatic, the fleets' and sectors' commanders, the allied commanders of his side: AI/PlayerCommand, AI/RegionCommand),
    // never the game master's. Before, a chase was taken at 0.8 times the enemy (0.6 on Attack, a trait as low as 0.1), a sector's jobs (guard,
    // lane cover, cover a landing, hold, patrol, escort) had no odds at all and a fleet action's hunt counted the group twice; strength counted
    // the enemy's ships alone, though his land air and coast defences join the auto-resolve (Battles.InReach, FieldDefences).
    // - What joins (JoinsAt): as his side knows it (SideView: his contacts under the fog; Invasions.Known: each enemy base as last seen), the enemy
    //   groups within the surface join range of the place (Battles.RangesAt), his known airfields' aircraft within the air join range (each worth
    //   LandAirShare of an anti-ship sortie, Battles.SortieAntiShipRating: about half of a field's aircraft are fighters; all of them together
    //   no more than his fields send into such a battle, Battles.SortieNeeds: Commander.InterceptShare of the group's strength), and his known
    //   coastal batteries (a middling ship each, UnitRatings.UnknownShip) and SAM sites (SamShare of one) within Invasions.DefencesNm. A job's
    //   area widens the place by its radius. So his land air alone never stops a group; with his ships or coast near, it does.
    // - Taken, kept or chased only at even odds or better (CommandRules.Odds, CommanderTraits.OddsOf: never under CommandRules.EvenOdds, a
    //   trait may raise it, never lower it).
    // - Break off (BreakOff): an Automatic task force at sea below even against what would join where it is turns for port, as the chase's
    //   "outmatched" break-off does.
    internal sealed partial class Commander
    {
        public const double LandAirShare = 0.5, SamShare = 0.5;

        // What would join a fight at `at` (a job's area `areaNm` round it) on the enemy's side against a group of strength `own`, as `view`'s
        // side knows it; `except`: a group counted apart (the chase's target). His fields' aircraft count as his fields would send them into
        // that battle (Battles.SortieNeeds: anti-ship aircraft for Commander.InterceptShare of our strength, no more), at most what they hold.
        internal double JoinsAt(SideView view, GeoPoint at, double own, double areaNm = 0, int except = 0)
        {
            // (A test world of the older rules, CampaignState.OldCommandOdds: nothing but the enemy itself, as before.)
            if (_state.OldCommandOdds)
                return 0;
            ContactRanges ranges = Battles.RangesAt(_orders?.Nav, at);
            double sum = 0, air = 0;
            foreach (KnownEnemy e in view.Enemies)
                if (e.MoverId != except && (e.Kind == ContactKind.Surface || e.Kind == ContactKind.Submarine) && !KnownConvoy(e)
                    && GeoPoint.DistanceNm(e.Position, at) <= ranges.SurfaceJoinNm + areaNm)
                    sum += Strength(e);
            if (_invasions == null)
                return sum;
            var places = new HashSet<string>(StringComparer.Ordinal);
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                string owner = _state.OwnerOf(b.id);
                if (owner == null || owner == view.SideId || !places.Add(_invasions.PlaceKey(b)))
                    continue;
                double nm = GeoPoint.DistanceNm(_state.Position(b), at);
                if (nm > ranges.AirJoinNm + areaNm || !(_invasions.Known(view.SideId, b) is BaseSighting seen))
                    continue;
                if (seen.ForcesAt != null)
                    air += seen.Aircraft * Battles.SortieAntiShipRating * LandAirShare;
                if (nm <= Invasions.DefencesNm + areaNm && seen.Batteries + seen.SamSites > 0)
                    sum += (seen.Batteries + SamShare * seen.SamSites) * UnitRatings.UnknownShip(_state, _catalog, owner);
            }
            return sum + Math.Min(air, InterceptShare * own);
        }

        // ((Item 20) An enemy and what would join him there against `own`: the chase's and the hunt's odds.)
        private double WithWhatJoins(SideView view, KnownEnemy enemy, double own) => Strength(enemy) + JoinsAt(view, enemy.Position, own, except: enemy.MoverId);

        // ((1.0.1 package 5: allied ships should not just hang in port; count what joins for both sides)
        // What would join `group` at `at` (a job's area `areaNm` round it) on our side: our other groups at sea (his, his fleets' and the allied
        // commanders': one side) within the surface join range, and our batteries and SAM sites within Invasions.DefencesNm (either side's
        // stand in a battle near them: Battles.DefenceSources). Groups working near each other so reach even odds together. Convoys never
        // count, as the enemy's don't. ((My call, measured) Not our fields' aircraft: the enemy's fields send sorties into a battle by
        // themselves (Battles.EnemySorties), ours only when he adds them in a battle he plays, never into one left to a commander; counted, an
        // allied group near Guam took a fight on Andersen's aircraft that never came and was sunk (AlliedHelpTests' full game).) `enemy`: what
        // it is weighed against (kept for the call's symmetry with JoinsAt).
        // ((1.0.5, A3: the friends count includes the arms that are coming) An arm of a
        // converge of his side's commanders (Converges): the other arms of it counted too wherever they are, coming to the same battle; `besides`:
        // groups counted apart by the caller (a converge's arms weighed together, ConvergeOdds), never twice.)
        internal double FriendsAt(SideView view, GeoPoint at, TaskForce group, double enemy, double areaNm = 0, ICollection<TaskForce> besides = null)
        {
            if (_state.OldCommandOdds)
                return 0;
            ContactRanges ranges = Battles.RangesAt(_orders?.Nav, at);
            double sum = 0;
            List<TaskForce> coming = group == null ? null : ArmsWith(group);
            foreach (TaskForce t in _state.TaskForces)
                if (t != group && t.SideId == view.SideId && t.Ships.Count > 0 && besides?.Contains(t) != true
                    && (t.AtSea && t.Convoy == null && GeoPoint.DistanceNm(t.Position, at) <= ranges.SurfaceJoinNm + areaNm || coming?.Contains(t) == true))
                    sum += Strength(t);
            if (_invasions == null)
                return sum;
            var places = new HashSet<string>(StringComparer.Ordinal);
            foreach (BaseDefinition b in _state.Definition.bases)
            {
                if (_state.OwnerOf(b.id) != view.SideId || GeoPoint.DistanceNm(_state.Position(b), at) > Invasions.DefencesNm + areaNm || !places.Add(_invasions.PlaceKey(b)))
                    continue;
                BaseSighting ours = OurBase(b);
                if (ours.Batteries + ours.SamSites > 0)
                    sum += (ours.Batteries + SamShare * ours.SamSites) * UnitRatings.UnknownShip(_state, _catalog, view.SideId);
            }
            return sum;
        }

        // (Our own base as it stands, looked at once a step: Invasions.Survey is not cheap.)
        private readonly Dictionary<string, BaseSighting> _ourBases = new Dictionary<string, BaseSighting>(StringComparer.Ordinal);
        private DateTime _ourBasesAt;

        private BaseSighting OurBase(BaseDefinition b)
        {
            if (_ourBasesAt != _state.Now)
            {
                _ourBases.Clear();
                _ourBasesAt = _state.Now;
            }
            if (!_ourBases.TryGetValue(b.id, out BaseSighting seen))
                _ourBases[b.id] = seen = _invasions.Survey(b);
            return seen;
        }

        // ((Both sides' joins) `group` and what would join it at `at` against `enemy` there.)
        private double OursAt(SideView view, TaskForce group, GeoPoint at, double enemy, double areaNm = 0) =>
            Strength(group) + FriendsAt(view, at, group, enemy, areaNm);

        // ((Both sides' joins) Whether `group` takes on (or, `holdOn`, keeps on chasing) a known enemy: him and what would join him against it
        // and what would join it there (CommanderTraits.Accepts, HoldsOn).
        private bool TakesOn(SideView view, CommandNode node, TaskForce group, KnownEnemy e, bool alone, bool holdOn = false)
        {
            double own = Strength(group), enemy = WithWhatJoins(view, e, own), ours = OursAt(view, group, e.Position, enemy);
            return holdOn ? CommanderTraits.HoldsOn(_state, node, ours, enemy, alone) : CommanderTraits.Accepts(_state, node, ours, enemy, alone);
        }

        // ((Item 20: "Break off: any automatic group below even against a known enemy in reach breaks off, back to port or out of reach, like
        // today's chase break-off") An Automatic task force of his at sea below even (CommanderTraits.HoldsOn: a Craven one sooner) against what
        // would join a fight where it is, counting what would join it too: its task dropped, its mission put away; work a sector gave it let go
        // (CommandTree.Release), so that the sector gives it work again by the odds; the player's own mission kept as its goal.
        // ((1.0.1 package 5: allied ships should not just hang in port) No longer home to port as such: to
        // port only when it needs fuel, weapons or repairs (CommanderTraits.NeedsPort); else at once the best other work it can do at even odds
        // (Cover), and to port only when nothing at all fits. The place and the enemy it broke off from kept for BrokeOffHours: it does not go
        // back there before, unless the odds there reach even counting that enemy (EvenAtGoal).
        private bool BreakOff(SideView view, SideAiState ai, AiContext context, CommandTree tree, CommandNode node, TaskForce group, AiTask task)
        {
            if (!Outmatched(view, node, group, out double own, out double enemy, out double ours))
                return false;
            if (task != null)
                ai.Tasks.Remove(task);
            tree.Release(_state, node, group);
            PutAway(group);
            (node.BrokeOffAt, node.BrokeOffPoint, node.BrokeOffEnemy) = (_state.Now, group.Position, enemy);
            Commanders.BrokeOff(_state, node);
            // ((1.0.5, A1: the break-off line shows no strength figures while the enemy is not held by the player's side)
            // Planned on the truth: the figures only while every enemy group counted is one his side holds and has identified (a truth
            // view knows every group's make-up); one held but not identified, "outmatched" alone; one not held, why it
            // broke off as an intelligence report of a stronger force, said once per group and enemy (FirstReport), "outmatched" after.)
            KnownEnemy unseen = Counted(view, group.Position, out _);
            // ((1.0.5, C3) "outmatched" alone, figures or not: the strength figures read as noise in the Situation tab and the feed.)
            const string why = "outmatched";
            string report = unseen != null && FirstReport(node, unseen.MoverId) ? IntelBrokeOff(_state, unseen.Position) : null;
            string needs = context == null ? null : CommanderTraits.NeedsPort(context, node, group);
            if (needs == null && Cover(view, ai, node, group, report != null ? $"{report}," : $"broke off ({why}),", stop: true))
                return true;
            Assign(ai, new ReturnTask { MoverId = group.Id });
            node.Refitting = true;
            Did(node, group, report != null ? $"{report}, returning to port{(needs != null ? $" ({needs})" : "")}"
                : $"broke off for port ({why}{(needs != null ? $"; {needs}" : "")})", stop: true);
            return true;
        }

        // BreakOff's own test, asked without acting: `group` below even (its commander's HoldsOn) against what would join a fight where it is
        // now, counting what would join it. ((1.0.5, B2) A covering group for which it fires is no free
        // group for its sector: RegionCommand.Available.)
        private bool Outmatched(SideView view, CommandNode node, TaskForce group, out double own, out double enemy, out double ours)
        {
            own = Strength(group);
            enemy = JoinsAt(view, group.Position, own);
            ours = own;
            if (enemy <= 0)
                return false;
            ours = own + FriendsAt(view, group.Position, group, enemy);
            return !CommanderTraits.HoldsOn(_state, node, ours, enemy, Alone(group));
        }

        // ((1.0.5, A1) Of the enemy groups JoinsAt counts at `at`: the nearest his side does not hold (null: none), and `unnamed`, whether one it
        // holds is not identified (NamedFor). Neither in a fog view.)
        private KnownEnemy Counted(SideView view, GeoPoint at, out bool unnamed)
        {
            unnamed = false;
            if (view.FogOfWar)
                return null;
            ContactRanges ranges = Battles.RangesAt(_orders?.Nav, at);
            KnownEnemy unseen = null;
            foreach (KnownEnemy e in view.Enemies)
            {
                if (!(e.Kind == ContactKind.Surface || e.Kind == ContactKind.Submarine) || KnownConvoy(e) || GeoPoint.DistanceNm(e.Position, at) > ranges.SurfaceJoinNm)
                    continue;
                if (!HeldBySide(view, e))
                {
                    if (unseen == null || GeoPoint.DistanceNm(e.Position, at) < GeoPoint.DistanceNm(unseen.Position, at))
                        unseen = e;
                }
                else if (!NamedFor(view, e))
                    unnamed = true;
            }
            return unseen;
        }

        // ((The cycle: it doesn't go back to the same spot within 24 h unless the odds there reach even) How long the
        // place and enemy of a break-off are kept; how far from it the place counts as the same (the open sea's surface join range).)
        public const double BrokeOffHours = 24;

        // The enemy at `at` (its area round it) as a broken-off group weighs it: what would join there, and within BrokeOffHours of a break-off
        // at that place (within the surface join range of it), no less than the enemy it broke off from (seen or not since).
        private double EnemyAt(SideView view, CommandNode node, TaskForce group, GeoPoint at, double areaNm)
        {
            double enemy = JoinsAt(view, at, Strength(group), areaNm);
            if (node.BrokeOffAt != default && (_state.Now - node.BrokeOffAt).TotalHours < BrokeOffHours && node.BrokeOffPoint is GeoPoint was
                && GeoPoint.DistanceNm(was, at) <= ContactRanges.OpenSea.SurfaceJoinNm + areaNm)
                enemy = Math.Max(enemy, node.BrokeOffEnemy);
            return enemy;
        }

        // Where its goal lies: the player's mission (a group it follows or escorts where that group is, else its point), or on a free hand where
        // it was handed over; null: none (its odds never stop it).
        private GeoPoint? GoalOf(CommandNode node, out double areaNm)
        {
            areaNm = 0;
            GroupMission work = node.Work;
            if (work != null)
            {
                areaNm = work.AreaNm;
                if (work.TargetId != 0 && _state.TaskForces.FirstOrDefault(t => t.Id == work.TargetId) is TaskForce other)
                    return other.Position;
                return work.Point.Equals(default(GeoPoint)) ? (GeoPoint?)null : work.Point;
            }
            return node.FreeHand ? node.HandedOverAt : null;
        }

        // Whether a broken-off group may take up its goal again: even odds there, counting what would join both sides (and the enemy it broke
        // off from, within BrokeOffHours, as EnemyAt). Re-checked at every plan while it covers elsewhere.
        internal bool EvenAtGoal(SideView view, CommandNode node, TaskForce group)
        {
            if (!(GoalOf(node, out double areaNm) is GeoPoint goal))
                return true;
            double enemy = EnemyAt(view, node, group, goal, areaNm);
            return enemy <= 0 || CommanderTraits.Accepts(_state, node, OursAt(view, group, goal, enemy, areaNm), enemy);
        }

        // (It takes the best job it can do at even odds, screening or covering
        // friendly waters toward it; never idle in port just because of odds, unless nothing at all fits.) A broken-off group's other work,
        // while the odds at its goal are below even: the nearest place toward its goal (or toward itself, with none) where it would take on what
        // is there at even odds, counting what joins both sides: beside one of our groups at sea within CoverReachNm (a convoy's escort, a
        // screen: "covering <group>"), or off one of our ports ("covering <port>'s waters"). Null: nothing fits anywhere.
        public const double CoverReachNm = 600;

        private (GeoPoint Point, string What)? CoverPlace(SideView view, CommandNode node, TaskForce group)
        {
            GeoPoint? goal = GoalOf(node, out _);
            GeoPoint from = group.AtSea ? group.Position : _state.Position(_state.Base(group.PortId));
            var places = new List<(GeoPoint Point, string What)>();
            foreach (TaskForce t in _state.TaskForces)
                if (t != group && t.SideId == group.SideId && t.AtSea && t.Ships.Count > 0 && GeoPoint.DistanceNm(t.Position, from) <= CoverReachNm)
                    places.Add((t.Position, $"covering {t.Name}"));
            foreach (BaseDefinition b in _state.Definition.bases)
                if (b.kind != BaseKind.AirBase && _state.OwnerOf(b.id) == group.SideId && GeoPoint.DistanceNm(_state.Position(b), from) <= CoverReachNm
                    && (_orders?.Nav == null || _orders.Nav.TrySnapToSea(_state.Position(b), out _)))
                    places.Add((_state.Position(b), $"covering {b.name}'s waters"));
            (GeoPoint Point, string What)? best = null;
            double bestNm = double.MaxValue;
            foreach (var place in places)
            {
                double nm = GeoPoint.DistanceNm(place.Point, goal ?? from) + 0.25 * GeoPoint.DistanceNm(place.Point, from);
                if (nm >= bestNm)
                    continue;
                double enemy = EnemyAt(view, node, group, place.Point, 0);
                if (enemy > 0 && !CommanderTraits.Accepts(_state, node, OursAt(view, group, place.Point, enemy), enemy))
                    continue;
                (best, bestNm) = (place, nm);
            }
            return best;
        }

        // Sends a broken-off group to its other work (CoverPlace): a CommandMoveTask marked Cover, re-checked at every plan (Commander.CommandOne:
        // back to its goal once even there). Already there: it stays, said quietly. False: nothing fits.
        private bool Cover(SideView view, SideAiState ai, CommandNode node, TaskForce group, string lead = null, bool stop = false)
        {
            if (!(CoverPlace(view, node, group) is var (point, what)))
                return false;
            GeoPoint sea = point;
            if (_orders?.Nav != null && !_orders.Nav.TrySnapToSea(point, out sea))
                return false;
            if (group.AtSea && GeoPoint.DistanceNm(group.Position, sea) <= StationTask.StationNm)
            {
                Did(node, group, lead != null ? $"{lead} {what}" : what, quiet: lead == null, stop: stop);
                return true;
            }
            if (!group.AtSea)
                return true;
            Assign(ai, new CommandMoveTask { MoverId = group.Id, Point = sea, Why = what, Cover = true });
            Did(node, group, lead != null ? $"{lead} {what}" : what, quiet: lead == null, stop: stop);
            return true;
        }
    }
}
