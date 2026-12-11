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
    // ((Rework P: no Australian ships in Japan and vice versa; a group appears and operates within 1,000 nm of one of its own
    // nation's bases) Its groups WORK in their navy's home waters too, not
    // only appear there (Cast, HomeWaters):
    // - Whom: on the game master's side after its takeover, every group (placed or from the starting order of battle) whose navy (its flag,
    //   Flags.OfTaskForce: the larger part, at exactly half its leader's) is not the US or Soviet one (HomeWaters.Superpower). Never the
    //   player's commanders (ForPlayer), a convoy, before the takeover or for a side the game master does not run.
    // - One gate, two places: a group is offered for a job only where it may go (CanReach, the reach test nearly every order's choice makes),
    //   and no task is given (Assign) whose goal lies beyond (HomeWaters.Allows): a station, a chase or interception (its wait or hold point,
    //   else its target), an escort, a lane raid or barrier, a patrol box, a blockade, a scout, a cover, the share's sends, a timed attack's arm,
    //   an ambush point, the shadow, the doorstep, the retask of a known group, a lone ship's regroup, a landing. A station refused so is a way
    //   home instead (it does not hover at the line).
    // - Exempt: going home (ReturnTask to a port within its waters or to its best port; a station or a chase already homeward; a patrol
    //   resupplying), the authored opening landings and their covers until settled (InvasionTask.Opening).
    // - At each plan (HoldToHomeWaters, before Home): a task whose goal has gone beyond (a chase whose target crossed the line, a station
    //   moved out) is dropped and its group stopped, Home then gives it its station or sends it home; a group itself beyond its waters (an
    //   older save, its harbour captured, a chase that crossed between plans) is sent to its navy's nearest harbour (ReturnTask), and may
    //   leave again by the normal rules. (Leftovers) A way home at sea to a port named beyond its waters turns for its navy's nearest harbour,
    //   away from the enemies it fought (ReturnTask.Away) and from a port a land front threatens (HomePort); a navy with no harbour left gets the
    //   plain way home (the side's best port). A landing is called back only for a lost port within its waters, to a port within them (Recall).
    // - Performance: on the plan clock only; a group's navy kept by its ships (_navyOf), the harbours cached by HomeWaters.
    internal sealed partial class Commander
    {
        // (The game master's home waters, the cast's own: set by CampaignAI.)
        internal HomeWaters Waters { get; set; }

        // (Off for the tests' "fails with the rule off" only.)
        internal static bool HoldsToHomeWaters = true;

        private readonly Dictionary<int, (long Ships, string Navy)> _navyOf = new Dictionary<int, (long, string)>();

        // The navy `group` of the side `ai` runs for is held to (null: none: a US or Soviet group, the player's commanders, before the takeover).
        internal string HeldNavy(SideAiState ai, TaskForce group)
        {
            if (!HoldsToHomeWaters || ForPlayer || Waters == null || ai == null || !ai.TakenOver || group == null || group.Convoy != null || group.Ships.Count == 0
                || group.SideId != ai.SideId || !Cast.GameMasterSide(_state, ai.SideId))
                return null;
            long ships = ShipsKey(group);
            if (!_navyOf.TryGetValue(group.Id, out var kept) || kept.Ships != ships)
            {
                if (_navyOf.Count > 4 * _state.TaskForces.Count + 64)
                    _navyOf.Clear();
                _navyOf[group.Id] = kept = (ships, Flags.OfTaskForce(_state, _catalog, group, group.Nation));
            }
            return kept.Navy == null || HomeWaters.Superpower(kept.Navy) ? null : kept.Navy;
        }

        // Whether `group` may be sent to `goal`: within its navy's home waters, or not held to them.
        internal bool MayGo(SideAiState ai, TaskForce group, GeoPoint goal) =>
            !(HeldNavy(ai, group) is string navy) || Waters.Allows(ai.SideId, navy, goal);

        // (CanReach's side.) The side's memory, for the gate in CanReach.
        private bool MayGo(string sideId, TaskForce group, GeoPoint goal) =>
            !HoldsToHomeWaters || ForPlayer || !_state.AiSides.TryGetValue(sideId, out SideAiState ai) || MayGo(ai, group, goal);

        // ((A box's ends 20-40 nm either side of a centre within reached past the line, the group stopped
        // with no task and counted as sent) Of a box's or a barrier's `points`, those `group` may go to (all of them for a group not held).
        private List<GeoPoint> HomePoints(SideAiState ai, TaskForce group, IEnumerable<GeoPoint> points) =>
            HeldNavy(ai, group) is string navy ? points.Where(p => Waters.Allows(ai.SideId, navy, p)).ToList() : points.ToList();

        // (A task Assign refused for the home waters: a station, a standing patrol or a port call (the
        // landing's regather, a stuck or hollow group's better port, a called port) is a way home to its navy's nearest harbour instead, at sea;
        // in port (or with no harbour to go to) a port call is marked failed, tried again StationTask.HomeRetryHours later (SideAiState.HomeFailed),
        // not at every plan, and a station or patrol not given (it stays in port). Anything else is simply not given (its caller picks another or
        // nothing).
        private void Refused(SideAiState ai, AiTask task, TaskForce group, string navy)
        {
            if (!(task is StationTask or PatrolTask or ReturnTask))
                return;
            if (group.AtSea && SendHome(ai, group, navy, (task as ReturnTask)?.Away))
                return;
            if (task is ReturnTask)
                ai.HomeFailed[group.Id] = _state.Now;
        }

        // The goal of `task` for the gate: where it sends its group (null: none to hold it to, or exempt: going home, an opening landing).
        private GeoPoint? GoalOf(AiTask task)
        {
            switch (task)
            {
                case StationTask station:
                    return station.Homeward ? (GeoPoint?)null : station.Point;
                case InterceptTask chase:
                    return chase.Homeward ? null : chase.WaitAt ?? chase.HoldAt ?? _state.Mover(chase.TargetId)?.Position;
                // (A box's or a patrol's points: each of them, in Allowed; its centre while it has none.)
                case LaneTask box:
                    return box.Points.Count > 0 ? (GeoPoint?)null : box.Center;
                case EscortTask escort:
                    return _state.Mover(escort.ConvoyId)?.Position;
                case CoverLandingTask cover:
                    return OpeningLanding(cover.LandingId) ? null : _state.Mover(cover.LandingId)?.Position;
                case CoverLaneTask lane:
                    return _seaLanes?.Network?.Segment(lane.SegmentId)?.Mid;
                case RegroupTask regroup:
                    return _state.Base(regroup.PortId) is BaseDefinition port ? _state.Position(port) : null;
                case InvasionTask invasion:
                    return invasion.Opening || invasion.Homeward || invasion.Landed ? null : _state.Base(invasion.BaseId) is BaseDefinition target ? _state.Position(target) : null;
                case ReturnTask back:
                    return back.PortId != null && _state.Base(back.PortId) is BaseDefinition to ? _state.Position(to) : null;
                default:
                    return null;
            }
        }

        private bool OpeningLanding(int landingId) =>
            _state.AiSides.Values.Any(a => a.Tasks.Any(t => t is InvasionTask { Opening: true, Landed: false, Homeward: false } o && o.MoverId == landingId));

        // Whether `task` may be given (Assign): its goal within its group's home waters, or none held.
        private bool Allowed(SideAiState ai, AiTask task, out TaskForce group, out string navy)
        {
            navy = null;
            // (In port too: CampaignState.Mover finds groups at sea only, so an order given in port (a port
            // call, a landing, a sortie to a box) went unheld.)
            group = task.MoverId == 0 ? null : _state.TaskForces.FirstOrDefault(t => t.Id == task.MoverId);
            if (group == null || !(HeldNavy(ai, group) is string n))
                return true;
            navy = n;
            // (A standing patrol's way home to resupply passes; one given in port, to sail when filled, is held as it would sail.)
            if (task is PatrolTask patrol && (!patrol.Resupplying || !group.AtSea))
                return patrol.Points.All(p => Waters.Allows(ai.SideId, n, p));
            if (task is LaneTask box && box.Points.Count > 0)
                return box.Points.All(p => Waters.Allows(ai.SideId, n, p));
            return !(GoalOf(task) is GeoPoint goal) || Waters.Allows(ai.SideId, n, goal);
        }

        // A way home to its navy's nearest harbour for `group` (HomePort: away from `away`, the enemies it fought, and from a port a land front
        // threatens, when it has one such). ((Rework P) A navy with no harbour left (all captured, its forces' home base not held
        // either: Syria after Tartus falls): at sea, the plain way home (ReturnTask with no port named: the side's best port), as any group's; in
        // port, nothing.) True: given.
        private bool SendHome(SideAiState ai, TaskForce group, string navy, GeoPoint? away = null)
        {
            if (Waters.HarbourIds(ai.SideId, navy).Count == 0)
            {
                if (!group.AtSea)
                    return false;
                if (ai.TaskOf(group.Id) is ReturnTask { PortId: null })
                    return true;
                ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
                ai.Tasks.Add(new ReturnTask { MoverId = group.Id, Id = _state.NextId(), Since = _state.Now, Away = away });
                _reserved.Add(group.Id);
                return true;
            }
            if (HomePort(ai.SideId, group, navy, away) is not string port)
                return false;
            if (ai.TaskOf(group.Id) is ReturnTask { PortId: string going } && going == port)
                return true;
            if (!group.AtSea && group.PortId == port)
                return false;
            ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
            var task = new ReturnTask { MoverId = group.Id, PortId = port, Id = _state.NextId(), Since = _state.Now, Away = away };
            ai.Tasks.Add(task);
            _reserved.Add(group.Id);
            return true;
        }

        // ((Rework P) The harbour of `navy` a way home turned by the hold sails for: the nearest (HomeWaters.NearestHarbourId), but
        // first one no land front threatens (Fronts.Threats: the 24 h warning) and, sent home after a battle (`away`), one whose bearing is more
        // than a right angle off the enemies', as Rhythm.SendHome picks its port. A loop over the navy's few harbours, only when there is a threat.
        private string HomePort(string sideId, TaskForce group, string navy, GeoPoint? away)
        {
            bool fronts = _state.Fronts.Threats.Any(t => t.SideId == sideId);
            double? enemy = away is GeoPoint e && GeoPoint.DistanceNm(group.Position, e) > 0.1 ? GeoPoint.BearingDeg(group.Position, e) : (double?)null;
            if (!fronts && enemy == null)
                return Waters.NearestHarbourId(sideId, navy, group.Position);
            bool Toward(string id) => enemy is double b && Math.Abs(((GeoPoint.BearingDeg(group.Position, _state.Position(_state.Base(id))) - b) % 360 + 540) % 360 - 180) <= 90;
            bool Threatened(string id) => fronts && _state.Fronts.Threats.Any(t => t.SideId == sideId && t.BaseId == id);
            return Waters.HarbourIds(sideId, navy).OrderBy(id => Threatened(id) ? 1 : 0).ThenBy(id => Toward(id) ? 1 : 0)
                .ThenBy(id => GeoPoint.DistanceNm(group.Position, _state.Position(_state.Base(id)))).ThenBy(id => id, StringComparer.Ordinal).FirstOrDefault();
        }

        // At each plan, before Home: a task whose goal has gone beyond its group's home waters is dropped (a chase given up at the line, its
        // group stopped, Home then gives it its station or sends it home); a group beyond them sent to its navy's nearest harbour. Its tally for
        // the tests and the long run: Held.
        internal int HeldToHome { get; private set; }

        private void HoldToHomeWaters(SideView view, SideAiState ai)
        {
            if (!HoldsToHomeWaters || ForPlayer || Waters == null || ai == null || !ai.TakenOver || !Cast.GameMasterSide(_state, ai.SideId))
                return;
            foreach (TaskForce group in Fleet(view))
            {
                if (!(HeldNavy(ai, group) is string navy))
                    continue;
                AiTask task = ai.TaskOf(group.Id);
                // ((Rework P6, package B) Nor a game master's keyed landing: it goes in or is beaten, never turned home by the
                // hold (its starting port is the side's nearest, whoever's waters: EnemyLandings.Ports).)
                if (task is InvasionTask { Opening: true } or InvasionTask { EnemyLandingKey: not null } || task is CoverLandingTask cover && OpeningLanding(cover.LandingId))
                    continue;
                // ((Rework P) A navy with no harbour left (its waters nowhere): at sea, the plain way home unless already homeward
                // (SendHome); in port, a task with a goal dropped (Assign gives it none: it waits there).
                if (Waters.HarbourIds(ai.SideId, navy).Count == 0)
                {
                    if (group.AtSea)
                    {
                        if (!(task is ReturnTask or StationTask { Homeward: true } or InterceptTask { Homeward: true } or InvasionTask { Homeward: true })
                            && SendHome(ai, group, navy))
                            HeldToHome++;
                    }
                    else if (task != null && !(task is ReturnTask) && !Allowed(ai, task, out _, out _))
                    {
                        ai.Tasks.Remove(task);
                        HeldToHome++;
                    }
                    continue;
                }
                GeoPoint at = group.AtSea || !(_state.Base(group.PortId) is BaseDefinition port) ? group.Position : _state.Position(port);
                if (!Waters.Allows(ai.SideId, navy, at))
                {
                    if (task is ReturnTask { PortId: string home } && Waters.Own(ai.SideId, navy, _state.Base(home)))
                        continue;
                    // ((A few nm over the line between plans is no 1,000 nm trip home) At sea, sailing back
                    // to a station or after a group within its waters: let be.
                    if (group.AtSea && task is StationTask { Homeward: false } or InterceptTask { Homeward: false } && Allowed(ai, task, out _, out _))
                        continue;
                    // A chase that took it over the line, its target beyond too: given up there, the group stopped; Home gives it its station
                    // this round, or sends it home when that is beyond as well.
                    if (group.AtSea && task is InterceptTask { Homeward: false } over)
                    {
                        ai.GaveUpChase[InterceptTask.ChaseKey(group.Id, over.TargetId)] = _state.Now;
                        ai.Tasks.Remove(over);
                        group.Route.Clear();
                        group.DestinationPortId = null;
                        HeldToHome++;
                        continue;
                    }
                    if (SendHome(ai, group, navy, (task as ReturnTask)?.Away))
                        HeldToHome++;
                    continue;
                }
                // (Its way home bound for a port beyond its waters (a far depot GoHome or a reroute chose): its navy's nearest harbour instead,
                // before it sails out and back.)
                if (group.AtSea && task is ReturnTask { PortId: null } or StationTask { Homeward: true } or InterceptTask { Homeward: true }
                    && _state.Base(group.DestinationPortId) is BaseDefinition bound && !Waters.Allows(ai.SideId, navy, _state.Position(bound)))
                {
                    if (SendHome(ai, group, navy, (task as ReturnTask)?.Away))
                        HeldToHome++;
                    continue;
                }
                if (task == null || task is ReturnTask { PortId: null } || Allowed(ai, task, out _, out _))
                    continue;
                // ((Rework P) A way home at sea to a port named beyond its waters (Rhythm.SendHome's after a battle, the authored
                // destination's, any port call given past the gate): its navy's nearest harbour instead, away from the enemies it fought, not
                // dropped with the group stopped at sea.)
                if (group.AtSea && task is ReturnTask back && SendHome(ai, group, navy, back.Away))
                {
                    HeldToHome++;
                    continue;
                }
                // (Its goal gone beyond: dropped there, the group stopped at the line, seen to by Home this round.)
                if (task is InterceptTask chase)
                    ai.GaveUpChase[InterceptTask.ChaseKey(group.Id, chase.TargetId)] = _state.Now;
                if (task is EscortTask or CoverLaneTask or CoverLandingTask && group.Mission != null)
                    group.Mission = null;
                ai.Tasks.Remove(task);
                if (group.AtSea)
                {
                    group.Route.Clear();
                    group.DestinationPortId = null;
                }
                HeldToHome++;
            }
        }
    }
}
