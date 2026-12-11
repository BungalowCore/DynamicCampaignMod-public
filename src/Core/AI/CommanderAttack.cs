using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P4, package C: several arms at once, on the same contact) The game master's timed
    // attack at each plan of a side it runs for (never ForPlayer; the rules and the record: Rhythm, AI/RhythmAttack):
    // - its arms sent (SendArms, from SendToShare): the share's free groups at his surface group, the nearest first in A3's order, each under
    //   his group's top and the region's: up to two surface arms holding their ring (Rhythm.Hold), and a free attack submarine ahead on his route
    //   by B1's rules with no roll, on his slot (SubArmPoint); the ordinary day's attack only where two arms can be had (the raid counting);
    // - the release (TimedAttacks, C4): each surface arm's hold point moved with him; an arm not on its ring Rhythm.HoldMostHours after the
    //   first is on its own leaves the attack (a plain chase); once all are on their rings the contact is reckoned (ContactDue: the slowest
    //   arm's closing time to 100 nm of him along his track, or, with a submarine arm ahead, when he reaches its point, Rhythm.HoldMostHours
    //   later at most) and each arm is released at the last plan that still brings it to 100 nm of him by then, the slowest first, all at most
    //   Rhythm.HoldMostHours after all were on their rings; with no surface arm, the contact is when he reaches the submarine's point;
    // - the raid (AttackRaid, C5: the bombers take off when the ships are released for the final run, so that they are in the
    //   battle with the ships): at the last plan that still brings it over him by the contact, on the plan's knowledge, no spotter; (a
    //   combined attack does not count as a raid) outside every raid limit, setting none; no field with ready aircraft in reach, or none
    //   launched, the attack goes without bombers;
    // - the end (C7): he entered port, his group sunk, Rhythm.AttackHours after it formed, or Back's quiet where he is: its arms' chases end
    //   (released already when its hours run out: they run on as plain chases).
    internal sealed partial class Commander
    {
        private TaskForce GroupOf(InterceptTask t) => _state.TaskForces.FirstOrDefault(g => g.Id == t.MoverId);

        // ((A group that is part of a combined attack stays with it until the attack ends; other groups
        // defend the base) Whether `t` is an arrival drawn as an arm of a timed attack still under way, placed and not yet sent at him
        // (SendArrivals): no other pass takes it (Free, Idle, Home's idle step, Organisable, GuardDepots), Defend's for a threat to its bases and
        // a landing's included. The arms already on their chases are no pass's anyway (Free and Idle take no InterceptTask). Free again once the
        // attack ends, any way (Rhythm.End and CallOff clear the arrival's AttackId or send it). Never for the player's commanders.)
        private bool AttackArrival(SideAiState ai, TaskForce t) => !ForPlayer && Rhythm.AttackArm(ai, t.Id);

        private void TimedAttacks(SideView view, SideAiState ai)
        {
            if (ForPlayer || _rhythm == null || !Rhythm.RunsFor(_state, ai.SideId))
                return;
            foreach (TimedAttack a in ai.Rhythm.Attacks.Where(x => x.Over == default).ToList())
            {
                TaskForce his = Rhythm.Recorded(_state, a.TaskForceId, a.LeadHullId);
                // ((P4: the 16 h end must not cut off a released attack) Run out after its release: its arms run on as
                // chases (B2: their 16 h from their release), not turned away in sight of him.)
                bool ranOut = (_state.Now - a.FormedAt).TotalHours > Rhythm.AttackHours;
                string end = his == null || his.Ships.Count == 0 ? "his group was sunk"
                    : !his.AtSea ? "he entered port"
                    : ranOut && a.ReleasedAt != default ? "it ran out after its release"
                    : ranOut ? "it ran out"
                    : Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, his.Position)) ? "the quiet" : null;
                if (end != null)
                {
                    Rhythm.End(_state, ai, a, end, plain: end == "it ran out after its release");
                    continue;
                }
                if (a.ReleasedAt == default)
                {
                    // (C4: "an arm that turns to a chase (B2) ... leaves it") Its submarine whose wait ended.
                    foreach (InterceptTask arm in Rhythm.ArmTasks(ai, a).Where(t => t.MoverId == a.SubArm && t.WaitAt == null).ToList())
                        LeaveAttack(a, arm);
                    // ((C1) A peak's attack at its first plan waits for its arms; any other with fewer than two is no attack: plain chases.)
                    if (_state.Now > a.FormedAt && Rhythm.Arms(ai, a) < 2)
                    {
                        Rhythm.End(_state, ai, a, "too few arms", plain: true);
                        continue;
                    }
                    Approach(ai, a, his);
                    if (a.Over != default)
                        continue;
                }
                AttackRaid(view, ai, a, his);
            }
        }

        // An arm let go from the attack, as a plain chase.
        private void LeaveAttack(TimedAttack a, InterceptTask arm)
        {
            Rhythm.Plain(_state, arm, GroupOf(arm));
            if (!a.Left.Contains(arm.MoverId))
                a.Left.Add(arm.MoverId);
        }

        // An arm of a converge of his side's commanders let go (Commander.Converges): its task dropped where it is, never a plain chase (nobody
        // goes inside contact range until all arms can be in the same battle); its commander takes up its work again.
        private void LeaveConverge(SideAiState ai, TimedAttack a, InterceptTask arm)
        {
            ai.Tasks.Remove(arm);
            if (GroupOf(arm) is TaskForce group)
                Drop(group);
            if (!a.Left.Contains(arm.MoverId))
                a.Left.Add(arm.MoverId);
        }

        // (C3, C4) The surface arms' rings moved with him and their release (see the class).
        // ((1.0.5, A3: the game master's approach reused) `allied`: a converge of his side's AI commanders on one of the game
        // master's groups (Commander.Converges): its arms hold on his side's geometry (Rhythm.Hold's `allied`); an arm let go leaves without
        // going in (LeaveConverge, not a plain chase); no "too few arms" end (its odds decide: Converges) and no wait for fog or rain (the game
        // master's own, CoveredContact). Every arm, a submarine too, holds a ring. False: the game master's, as before.)
        private void Approach(SideAiState ai, TimedAttack a, TaskForce his, bool allied = false)
        {
            List<InterceptTask> arms = Rhythm.ArmTasks(ai, a);
            InterceptTask sub = arms.FirstOrDefault(t => t.MoverId == a.SubArm && t.WaitAt != null);
            List<InterceptTask> surface = arms.Where(t => t != sub && t.Released == default && t.WaitAt == null).ToList();
            var bearings = new List<double>();
            void Leave(InterceptTask arm)
            {
                if (allied)
                    LeaveConverge(ai, a, arm);
                else
                    LeaveAttack(a, arm);
            }
            foreach (InterceptTask arm in surface.ToList())
            {
                TaskForce group = GroupOf(arm);
                if (group == null || _rhythm.Hold(his, group, arm, bearings, allied) == null)
                {
                    Leave(arm);
                    surface.Remove(arm);
                    continue;
                }
                bearings.Add(arm.HoldBearing.Value);
            }
            List<InterceptTask> on = surface.Where(t => GroupOf(t) is TaskForce g && g.AtSea && _rhythm.OnRing(his, g, t)).ToList();
            if (on.Count > 0 && a.FirstOnRing == default)
                a.FirstOnRing = _state.Now;
            if (a.FirstOnRing != default && (_state.Now - a.FirstOnRing).TotalHours >= Rhythm.HoldMostHours - 1e-9)
                foreach (InterceptTask late in surface.Where(t => !on.Contains(t)).ToList())
                {
                    Leave(late);
                    surface.Remove(late);
                }
            if (!allied && _state.Now > a.FormedAt && Rhythm.Arms(ai, a) < 2)
            {
                Rhythm.End(_state, ai, a, "too few arms", plain: true);
                return;
            }
            if (surface.Count == 0)
            {
                // (C5: "with no surface arm, when he reaches the submarine's point") Once the submarine waits there.
                // ((1.0.4 contact rings, S6.1) Met where his sensors find her: Rhythm.MeetNm.)
                if (sub != null && GroupOf(sub) is TaskForce boat && sub.WaitAt is GeoPoint point && GeoPoint.DistanceNm(boat.Position, point) <= Rhythm.WaitPlacedNm
                    && Rhythm.HoursWithin(his, point, _rhythm.MeetNm(his, boat)) is double reach && !double.IsInfinity(reach))
                {
                    a.ContactDue = _state.Now.AddHours(reach);
                    a.ReleasedAt = _state.Now;
                }
                return;
            }
            if (on.Count < surface.Count)
                return;
            if (a.AllOnRing == default)
                a.AllOnRing = _state.Now;
            var closing = surface.ToDictionary(t => t, t => _rhythm.ClosingHours(GroupOf(t), his));
            double slowest = closing.Values.Max();
            if (a.ContactDue == default)
            {
                double wait = slowest;
                if (sub != null && Rhythm.HoursWithin(his, sub.WaitAt.Value, _rhythm.MeetNm(his, GroupOf(sub))) is double h && !double.IsInfinity(h) && h > slowest)
                    wait = Math.Min(h, slowest + Rhythm.HoldMostHours);
                // ((Rework P8, package W4: the enemy prefers to attack under fog or rain that is already there) With no boat waiting
                // ahead (its point fixes the minute), the first minute of its window (the slowest arm's closing time, up to the ring's
                // Rhythm.HoldMostHours on) that has fog or rain where he will be; none, the first as built. No roll, no window widened.)
                else if (sub == null && !allied)
                    wait = CoveredContact(his, slowest);
                a.ContactDue = _state.Now.AddHours(wait);
            }
            bool late2 = (_state.Now - a.AllOnRing).TotalHours >= Rhythm.HoldMostHours - 1e-9;
            foreach (InterceptTask arm in surface)
                if (late2 || _state.Now.AddHours(CampaignAI.PlanEveryHours + closing[arm]) > a.ContactDue.AddHours(CampaignAI.PlanEveryHours / 2))
                {
                    arm.Released = _state.Now;
                    arm.HoldAt = null;
                    arm.HoldBearing = null;
                    arm.AimedAt = null;
                    if (GroupOf(arm) is TaskForce group)
                        Drop(group);
                    if (a.ReleasedAt == default)
                        a.ReleasedAt = _state.Now;
                }
        }

        // ((Rework P8, package W4) The contact's hours from now for a timed attack whose slowest arm closes in `slowest` hours: the first plan's
        // step of [slowest, slowest + Rhythm.HoldMostHours] at which the model has fog or rain where he is reckoned to be then (StormRules.Covered),
        // else `slowest`. Only for a side the game master runs (the timed attack is its alone) and within the forecast.)
        private double CoveredContact(TaskForce his, double slowest)
        {
            if (!StormRules.Enabled || !(_orders?.Weather?.Sample is Func<GeoPoint, DateTime, Sim.WeatherSample> sample))
                return slowest;
            for (double t = slowest; t <= slowest + Rhythm.HoldMostHours + 1e-9; t += CampaignAI.PlanEveryHours)
            {
                if (t > Sim.WeatherModel.ForecastHours)
                    break;
                if (StormRules.Covered(sample(Rhythm.Reckoned(his, t), Sim.WeatherTimeline.HourOf(_state.Now.AddHours(t)))))
                    return t;
            }
            return slowest;
        }

        // (C5) The attack's raid: once the contact is reckoned, at the last plan that still brings it over him by then (its flight from the
        // nearest field in reach at its cruise, Rhythm.RaidHours), a raid at him by StrikeAt (no spotter, no raid limit).
        // ((1.0.5, A3: a timed air raid from bases and carriers in reach arrives with the contact, as the game master's AttackRaid
        // does, if the existing air rules allow it) `allied`: a converge of his side's commanders: the timing alone (RaidDue); its base and
        // carrier commanders fly it by their own rules when it is due (BaseCommand.Strike, ConvergeRaidDue), never StrikeAt.)
        private void AttackRaid(SideView view, SideAiState ai, TimedAttack a, TaskForce his, bool allied = false)
        {
            if (!a.Raid || a.RaidFlown != default || a.ContactDue == default)
                return;
            double ahead = Math.Max(0, (a.ContactDue - _state.Now).TotalHours);
            if (!(_rhythm.RaidHours(ai.SideId, Rhythm.Reckoned(his, ahead)) is double flight))
            {
                a.Raid = false;
                a.RaidWhy = "no field reaches him";
                return;
            }
            a.RaidDue = a.ContactDue.AddHours(-flight);
            if (allied)
                return;
            if (_state.Now.AddHours(CampaignAI.PlanEveryHours + flight) <= a.ContactDue.AddHours(CampaignAI.PlanEveryHours / 2))
                return;
            KnownEnemy enemy = view.Enemies.FirstOrDefault(e => e.MoverId == his.Id);
            if (enemy != null && StrikeAt(view, ai, enemy, spaced: true, attackId: a.Id))
                a.RaidFlown = _state.Now;
            else
            {
                a.Raid = false;
                a.RaidWhy = enemy == null ? "not in its picture" : "barred";
            }
        }

        // (C2, C3) The arms the share can send at `his` (`target`) for attack `a` (null: the ordinary day's roll, before it is formed), of `able`
        // in its order: surface groups holding their ring (a bearing found: Rhythm.Hold) and one attack submarine ahead on his route
        // (SubArmPoint), at most `room`, each under his group's top and the region's as SendToShare's own checks count them.
        private List<(TaskForce Group, InterceptTask Chase, Rhythm.AheadPoint? Wait)> ArmsFor(SideView view, SideAiState ai, RegionPace p, HisGroup his, TaskForce target,
                                                                                               List<TaskForce> able, TimedAttack a, int room)
        {
            var arms = new List<(TaskForce, InterceptTask, Rhythm.AheadPoint?)>();
            double committed = his.Committed, region = p.Committed;
            bool subWanted = a == null || a.SubArm == 0 && a.SubArrivalId == 0;
            var bearings = a == null ? new List<double>() : Rhythm.ArmTasks(ai, a).Where(t => t.HoldBearing != null).Select(t => t.HoldBearing.Value).ToList();
            // ((P4: the aim is one battle) With its submarine arm already waiting ahead (a free boat or an
            // arrival), a surface arm only where it can close to him a plan before he reaches the boat's point: else he meets the boat alone.)
            GeoPoint? boatPoint = a == null ? null
                : Rhythm.ArmTasks(ai, a).FirstOrDefault(t => t.MoverId == a.SubArm && t.WaitAt != null)?.WaitAt
                  ?? ai.Arrivals.FirstOrDefault(x => x.Id == a.SubArrivalId && x.AttackId == a.Id && x.WaitAt != null)?.WaitAt;
            TaskForce boatGroup = a == null || a.SubArm == 0 ? null : _state.TaskForces.FirstOrDefault(t => t.Id == a.SubArm);
            double? boatHours = boatPoint is GeoPoint b ? Rhythm.HoursWithin(target, b, _rhythm.MeetNm(target, boatGroup)) : null;
            foreach (TaskForce group in able)
            {
                if (arms.Count >= room)
                    break;
                double strength = Strength(group);
                bool counted = ai.Rhythm.CommittedIn.TryGetValue(group.Id, out string was) && was == p.Region;
                if (committed + strength > his.Top + 1e-6 || !counted && region + strength > p.Top + 1e-6)
                    continue;
                InterceptTask chase = Leashed(new InterceptTask { MoverId = group.Id, TargetId = target.Id, Why = "intercepting the enemy" }, group);
                Rhythm.AheadPoint? wait = null;
                if (Submarines(group))
                {
                    if (!subWanted || arms.Any(x => Submarines(x.Item1)) || !(SubArmPoint(view, ai, target, group) is Rhythm.AheadPoint w))
                        continue;
                    wait = w;
                    chase.WaitAt = w.At;
                    chase.WaitUntil = _state.Now.AddHours(w.Hours + Rhythm.AmbushOverHours);
                }
                else if (boatHours is double reach && _rhythm.ClosingHours(group, target) > reach - CampaignAI.PlanEveryHours)
                    continue;
                else if (_rhythm.Hold(target, group, chase, bearings) is GeoPoint)
                    bearings.Add(chase.HoldBearing.Value);
                else
                    continue;
                arms.Add((group, chase, wait));
                committed += strength;
                if (!counted)
                    region += strength;
            }
            // (The submarine's point: where he is when the surface arms, from where they are, close to 100 nm of him, plus the half hour of a
            // plan; the attack's surface arms already holding counted too.)
            int boatAt = arms.FindIndex(x => Submarines(x.Item1));
            if (boatAt >= 0)
            {
                // ((1.0.4 contact rings, S6.1) Each surface arm's own time to its ring first (from where it is to its hold point at its map
                // speed), then its closing time: the boat is met where his sensors find her, no longer at her point, so the forming time counts.)
                IEnumerable<(TaskForce Group, GeoPoint? HoldAt)> surface = arms.Where(x => !Submarines(x.Item1)).Select(x => (x.Item1, x.Item2.HoldAt))
                    .Concat(a == null ? Enumerable.Empty<(TaskForce, GeoPoint?)>()
                                      : Rhythm.ArmTasks(ai, a).Where(t => t.WaitAt == null).Select(t => (GroupOf(t), t.HoldAt)).Where(x => x.Item1 != null));
                double closing = surface.Select(x => _rhythm.ClosingHours(x.Group, target)).DefaultIfEmpty(0).Max();
                double ready = surface.Select(x => ToRingHours(x.Group, x.HoldAt) + _rhythm.ClosingHours(x.Group, target)).DefaultIfEmpty(0).Max();
                var (boat, chase, _) = arms[boatAt];
                if (closing > 0 && SubArmPoint(view, ai, target, boat, ready + CampaignAI.PlanEveryHours) is Rhythm.AheadPoint w)
                {
                    chase.WaitAt = w.At;
                    chase.WaitUntil = _state.Now.AddHours(w.Hours + Rhythm.AmbushOverHours);
                    arms[boatAt] = (boat, chase, w);
                }
            }
            return arms;
        }

        // ((1.0.4 contact rings, S6.1) A surface arm's hours to its hold point at its map speed (0: none, or it doesn't move).)
        private static double ToRingHours(TaskForce group, GeoPoint? holdAt) =>
            holdAt is GeoPoint h && Sim.Movement.MapKnots(group) is double knots && knots > 0 ? GeoPoint.DistanceNm(group.Position, h) / knots : 0;

        // ((Any combined attack) The boats a timed attack may take as its submarine arm on top of the share's free groups: its
        // submarine groups on a campaign.json standing patrol that is not a `hold` one (Fleet leaves the SSBN bastion out), on that patrol now
        // (a PatrolTask), within the reach the other arms use (InterceptReachNm, CanReach), not beaten nor given up on him, the nearest first.
        // The share alone never takes them (ShareSends). Its patrol given back when the attack ends, any way: its chase ended, no known-group
        // mission (Rhythm.MarkJobDone leaves a patrol's force out), Home's idle step or AssignStandingPatrols gives the patrol again; its name
        // kept, RefillPatrols never takes its patrol meanwhile.)
        // (The share's own filters on every send too: one that fought him lately only while still
        // InterceptShare of him, none he evaded.)
        private List<TaskForce> PatrolBoats(SideView view, SideAiState ai, TaskForce target, List<TaskForce> fleet)
        {
            double need = InterceptShare * Strength(target);
            return fleet.Where(t => Submarines(t) && !Ballistic(t) && ai.TaskOf(t.Id) is PatrolTask && _state.Definition.patrols.Any(p => p.force == t.Name && !p.hold)
                             && GeoPoint.DistanceNm(t.Position, target.Position) <= InterceptReachNm && Free(ai, t) && !Beaten(ai, t)
                             && (!Rhythm.FoughtLately(_state, ai, t.Id, target.Id) || Strength(t) >= need) && !Evaded(t, target.Id)
                             && !InterceptTask.GaveUp(ai, _state, t.Id, target.Id) && CanReach(view, t, target.Position))
                .OrderBy(t => GeoPoint.DistanceNm(t.Position, target.Position)).ThenBy(t => t.Id).ToList();
        }

        // (C3: "The submarine arm lies ahead on his route by B1-B2's rules ... it uses that task force's slot (B1); no route or no slot, no
        // submarine arm") The nearest wait point ahead of `his` that `boat` reaches an hour before him and can sail to, with no roll; his slot
        // free, his route stood, no hidden submarine of P5's met him lately (B4); null: none.
        // ((C3: "aimed at the route point he reaches when the surface arms reach 100 nm of him") The first such point he reaches no sooner than
        // `leastHours` from now (the surface arms' closing time), else the last that passes.)
        private Rhythm.AheadPoint? SubArmPoint(SideView view, SideAiState ai, TaskForce his, TaskForce boat, double leastHours = 0)
        {
            if (!_rhythm.SlotFree(ai, his) || _rhythm.SubmarineBarred(ai.Rhythm, his) || !_rhythm.Ahead(ai, his).Any(x => x.Nm >= Rhythm.AmbushAheadNm))
                return null;
            Rhythm.AheadPoint? last = null;
            // ((1.0.4 contact rings, S6.1) The boat is met where his sensors find her (Rhythm.MeetNm), before he reaches her point: the first
            // point he comes within that reach of no sooner than `leastHours`.)
            double meet = _rhythm.MeetNm(his, boat);
            foreach (Rhythm.AheadPoint w in _rhythm.WaitPoints(ai.SideId, ai, his, boat))
                if (CanReach(view, boat, w.At))
                {
                    if ((leastHours <= 0 || Rhythm.HoursWithin(his, w.At, meet) is double met && !double.IsInfinity(met) && met >= leastHours))
                        return w;
                    last = w;
                }
            return last;
        }

        // (C2) The arms sent: each a chase of him through the gate (Paced), its attack's, counted at his group and in the region as SendToShare
        // counts; the submarine's wait set on his slot (Rhythm.SetAmbush). The count of those sent.
        private int SendArms(SideAiState ai, RegionPace p, HisGroup his, TaskForce target, TimedAttack a, bool mine, Dictionary<int, HisGroup> hisById,
                             List<(TaskForce Group, InterceptTask Chase, Rhythm.AheadPoint? Wait)> arms)
        {
            int sent = 0;
            foreach (var (group, chase, wait) in arms)
            {
                double before = p.Committed, strength = Strength(group);
                bool counted = ai.Rhythm.CommittedIn.TryGetValue(group.Id, out string was) && was == p.Region;
                if (his.Committed + strength > his.Top + 1e-6 || !counted && p.Committed + strength > p.Top + 1e-6 || !Paced(ai, group, target.Position))
                    continue;
                AiTask had = ai.TaskOf(group.Id);
                int? sentAt = Rhythm.TargetOf(had);
                chase.AttackId = a.Id;
                Assign(ai, chase);
                if (ai.TaskOf(group.Id) != chase)
                    continue;
                Drop(group);
                Paced(ai, group, target.Position, commit: true);
                if (!counted && p.Committed <= before + 1e-9)
                    p.Committed += strength;
                if (mine)
                    p.CommittedMine += strength;
                his.Committed += strength;
                _countedAt.Add(group.Id);
                if (counted && sentAt is int old && old != target.Id && hisById.TryGetValue(old, out HisGroup previous))
                    previous.Committed = Math.Max(0, previous.Committed - strength);
                if (wait is Rhythm.AheadPoint set)
                {
                    _rhythm.SetAmbush(ai.SideId, ai, target, set, group.Id, 0, true, false);
                    a.SubArm = group.Id;
                }
                sent++;
            }
            return sent;
        }
    }
}
