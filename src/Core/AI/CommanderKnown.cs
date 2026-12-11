using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P4, package D) The game master's passes after the fight, at each plan of a side it runs for
    // (Rhythm.RunsFor; never ForPlayer). The rules and the records: Rhythm, AI/RhythmKnown.
    // - Known groups (KnownGroups, from Home at the plan only, D1): a group of the side at sea whose attacking chase ended (RhythmState.JobDone),
    //   not beaten, needing no port, of a kind the share sends (ShareSends), that he holds anything on (Rhythm.HeHolds): strong (Rhythm.Strong)
    //   it shadows his nearest surface task force at sea within Rhythm.KnownReachNm for up to Rhythm.ShadowHours (D2, a chase holding
    //   Rhythm.ShadowPoint, moved each plan), then joins a timed attack forming in its reach that lacks its kind of arm, else raids his nearest
    //   trunk (Commander.LaneRaid, held Rhythm.RaiderStayHours); nothing of his within reach, straight to that; refused both, as today. Weakened:
    //   it falls back (StationTask.FallBack) within DefendingNm of its nearest base under its fighters until he holds nothing on it or
    //   Rhythm.FallBackHours, then home.
    // - The limping group (Limping, in Cover; Rescues, D3): two fighters over a beaten group of the side on its way home that he holds anything
    //   on, when a field of its reaches it; a fresh group sent at his chaser (his surface group within Rhythm.LimpNm nearer than at the last
    //   plan, or whose route ends within Rhythm.LimpRouteEndNm of it) at a peak there always, else on the rescue's roll at the Counter share;
    //   counted in the share under his group's top; the one thing that passes Back's quiet.
    // - His cripples (Cripples, D4): at the first plan when a task force of his that lost a ship turns for home, one roll at the Counter share:
    //   on it a counter raid where a field reaches it and it is worth one, else a free group on a chase that ends Rhythm.CrippleStopNm from his
    //   base; nothing inside that, nothing in Back's quiet.
    internal sealed partial class Commander
    {
        // (The groups this plan's passes counted at a group of his themselves (SendCounted, SendArms): SendToShare's count of the plan's
        // earlier sends leaves them out. Cleared each round: PlanRound.)
        private readonly HashSet<int> _countedAt = new HashSet<int>();

        private void KnownGroups(SideView view, SideAiState ai)
        {
            if (ForPlayer || _rhythm == null || !Rhythm.RunsFor(_state, ai.SideId) || !Rhythm.Paced(_state))
                return;
            RhythmState r = ai.Rhythm;
            // (D2) The shadows: moved with him, or ended (he is gone or in port, its hours, the quiet where he is, no point), then the next step.
            foreach (InterceptTask s in ai.Tasks.OfType<InterceptTask>().Where(t => t.Shadow && !t.Homeward).ToList())
            {
                TaskForce group = GroupOf(s);
                if (group == null || !group.AtSea)
                    continue;
                TaskForce his = _state.Mover(s.TargetId) as TaskForce;
                bool over = his == null || !his.AtSea || his.Ships.Count == 0 || _state.Now >= s.ShadowUntil
                            || Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, his.Position)) || _rhythm.ShadowPoint(his, group, s) == null;
                if (!over)
                    continue;
                ai.Tasks.Remove(s);
                Drop(group);
                if (AiTask.NeedsPort(_state, _catalog, group) == null && !Beaten(ai, group) && !r.BeatenAt.ContainsKey(group.Id))
                    NextStep(view, ai, group);
            }
            // (D1) The jobs done since the last plan.
            foreach (var done in r.JobDone.OrderBy(j => j.Value).ThenBy(j => j.Key).ToList())
            {
                r.JobDone.Remove(done.Key);
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == done.Key) is TaskForce group) || !group.AtSea || group.SideId != ai.SideId)
                    continue;
                AiTask task = ai.TaskOf(group.Id);
                // ((1.0.1, game master takeover, package 3) Or sent home idle since its job ended (ReturnTask.Idle): its next step as before.)
                if (!(task is null || task is StationTask { Homeward: false, Guard: false, FallBack: false } || task is ReturnTask { Idle: true })
                    || _guards.Contains(group.Id) || _reserved.Contains(group.Id))
                    continue;
                if (Beaten(ai, group) || r.BeatenAt.ContainsKey(group.Id) || AiTask.NeedsPort(_state, _catalog, group) != null
                    || !ShareSends(_state, _catalog, ai, group) || !_rhythm.HeHolds(group))
                    continue;
                if (!_rhythm.Strong(group))
                {
                    FallBack(view, ai, group);
                    continue;
                }
                // ((Rework P8, package T2 (f): "a known group skipping its shadow") Bold (its own commander when big, else its area's admiral):
                // it joins a timed attack forming in its reach first and skips the shadow; none to join, as today.)
                // ((The trade, R6) One job traded for another for the same group: it stands where the join really happens now (JoinAttack: an
                // attack forming with room that lacks this kind of arm, by the attack's own limits); otherwise it shadows as with no style. Told as
                // a trade only where the move without the style would have been a shadow (none had yet, one to be given: ShadowFor, asked only for
                // the long run's count); else both moves are the same join.
                // (KnownGuarded off, the tests' rule-off: the turn as it was before R6, the shadow skipped
                // whatever comes of the join: the known group's next step exactly as NextStep takes it (the join, tried here once, else
                // the lane raid). No other path: with the switch on, a failed join is followed by what no style would do.)
                if (EnemyStyle.OfGroup(_state, _catalog, group) == EnemyStyle.Kind.Bold)
                {
                    string key = $"known:{group.Id}:{_state.Now:yyyyMMddHHmm}";
                    bool traded = EnemyStyle.Turned != null && !Rhythm.Shadowed(r, group.Id, _state.Now) && ShadowFor(view, ai, group, give: false) != null;
                    bool joined = JoinAttack(view, ai, group);
                    if (joined || !EnemyStyle.KnownGuarded)
                    {
                        EnemyStyle.Stands(ai.SideId, EnemyStyle.Kind.Bold, default, default, certain: true, "a known group skips its shadow", key, tell: traded);
                        if (!joined)
                            RaidLane(view, ai, group);
                        continue;
                    }
                }
                if (Rhythm.Shadowed(r, group.Id, _state.Now) || !Shadow(view, ai, group))
                    NextStep(view, ai, group);
            }
            // (D1) The fall-backs over: he holds nothing on it, or its hours: home.
            foreach (StationTask f in ai.Tasks.OfType<StationTask>().Where(t => t.FallBack && !t.Homeward).ToList())
                if (_state.TaskForces.FirstOrDefault(t => t.Id == f.MoverId) is TaskForce g && g.AtSea && (_state.Now >= f.Until || !_rhythm.HeHolds(g)))
                    Rhythm.SendHome(_state, ai, g);
        }

        // (D1, D2) `group` shadows his nearest surface task force at sea within Rhythm.KnownReachNm (not a convoy, not submarines): not in Back's
        // quiet where he is, through the gate and under his group's top and the region's, counted at him like a chase. False: none.
        private bool Shadow(SideView view, SideAiState ai, TaskForce group) => ShadowFor(view, ai, group, give: true) != null;

        // ((The trade, R6) The shadow `group` would be given: with `give`, given (Shadow); without, only asked by the same tests (SendCounted's
        // gate: Gate), nothing written. Null: none.)
        private InterceptTask ShadowFor(SideView view, SideAiState ai, TaskForce group, bool give)
        {
            // ((P4: his command first) In Career his own command's task forces first (HisGroup.Mine,
            // Rhythm.Measure's), then the allies'.)
            var mine = new HashSet<int>(ai.Rhythm.Pace.Values.SelectMany(x => x.Groups).Where(g => g.Mine).Select(g => g.Id));
            TaskForce his = _state.TaskForces
                .Where(t => _state.IsPlayerSide(t.SideId) && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && !Submarines(t)
                            && GeoPoint.DistanceNm(t.Position, group.Position) <= Rhythm.KnownReachNm)
                .OrderBy(t => mine.Contains(t.Id) ? 0 : 1).ThenBy(t => GeoPoint.DistanceNm(t.Position, group.Position)).ThenBy(t => t.Id).FirstOrDefault();
            if (his == null)
                return null;
            string region = Rhythm.RegionKey(_state, his.Position);
            if (Rhythm.Quiet(_state, ai, region) || Evaded(group, his.Id) || !CanReach(view, group, his.Position)
                || !(ai.Rhythm.Pace.TryGetValue(region, out RegionPace p) && p.Group(his.Id) is HisGroup at))
                return null;
            var chase = new InterceptTask { MoverId = group.Id, TargetId = his.Id, Why = "shadowing the enemy", Shadow = true, ShadowUntil = _state.Now.AddHours(Rhythm.ShadowHours) };
            if (!give)
                return Gate(ai, p, at, his, group, chase, rescue: false) && AssignAllowed(ai, chase) ? chase : null;
            if (!SendCounted(ai, p, at, his, group, chase, rescue: false))
                return null;
            Rhythm.Known(ai.Rhythm, _state.Now, group.Id, his.Id, KnownMove.ShadowStep);
            return chase;
        }

        // (SendCounted's gate, nothing given: under his group's top and the region's, the pace's gate (Paced, not committed), a shadow's point.)
        private bool Gate(SideAiState ai, RegionPace p, HisGroup at, TaskForce his, TaskForce group, InterceptTask chase, bool rescue)
        {
            double strength = Strength(group);
            bool counted = ai.Rhythm.CommittedIn.TryGetValue(group.Id, out string was) && was == p.Region;
            if (at.Committed + strength > at.Top + 1e-6 || !counted && p.Committed + strength > p.Top + 1e-6 || !Paced(ai, group, his.Position, rescue: rescue))
                return false;
            return !chase.Shadow || _rhythm.ShadowPoint(his, group, chase) != null;
        }

        // A chase of `his` by `group` (a shadow's point found first) given through the gate, under his group's top and the region's (the
        // defence near its bases, which the gate lets by uncounted, counted all the same), counted at him and in the region as SendToShare counts.
        private bool SendCounted(SideAiState ai, RegionPace p, HisGroup at, TaskForce his, TaskForce group, InterceptTask chase, bool rescue)
        {
            double strength = Strength(group), before = p.Committed;
            bool counted = ai.Rhythm.CommittedIn.TryGetValue(group.Id, out string was) && was == p.Region;
            if (!Gate(ai, p, at, his, group, chase, rescue))
                return false;
            Assign(ai, chase);
            if (ai.TaskOf(group.Id) != chase)
                return false;
            Drop(group);
            Paced(ai, group, his.Position, commit: true, rescue: rescue);
            if (!counted && p.Committed <= before + 1e-9)
                p.Committed += strength;
            // ((P4) In Career, sent at his command's group: in the peak's part on it too, as SendArms counts.)
            if (at.Mine)
                p.CommittedMine += strength;
            at.Committed += strength;
            _countedAt.Add(group.Id);
            return true;
        }

        // (D1: "then joins an attack forming within its reach that lacks its kind of arm (C2), else raids his nearest trunk") The known
        // group's second step; nothing to be had: as today (on station, Home).
        private void NextStep(SideView view, SideAiState ai, TaskForce group)
        {
            if (!JoinAttack(view, ai, group))
                RaidLane(view, ai, group);
        }

        // A timed attack forming (room for an arm) at a task force of his within InterceptReachNm that `group` can reach and that has no arm of
        // its kind (a submarine arm; a surface arm, a group or an arrival not yet placed): `group` its arm by C2-C3's rules (ArmsFor, SendArms).
        private bool JoinAttack(SideView view, SideAiState ai, TaskForce group)
        {
            bool sub = Submarines(group);
            foreach (TimedAttack a in ai.Rhythm.Attacks.Where(x => Rhythm.Forming(x) && Rhythm.Room(ai, x)).OrderBy(x => x.Id).ToList())
            {
                // ((R3 over the whole plan) An attack a draw's bold turn formed in this very plan
                // (Rhythm.StyledInDraw) takes no known group either, as it takes none of the share's (Commander.SendToShare): without the style
                // there is no attack, so the group shadows or raids a lane. From its next plan on it takes them as any forming attack.)
                if (EnemyStyle.DrawnAttackSends && _rhythm.StyledInDraw(a))
                    continue;
                TaskForce his = Rhythm.Recorded(_state, a.TaskForceId, a.LeadHullId);
                if (his == null || !his.AtSea || GeoPoint.DistanceNm(group.Position, his.Position) > InterceptReachNm || Evaded(group, his.Id)
                    || InterceptTask.GaveUp(ai, _state, group.Id, his.Id) || !CanReach(view, group, his.Position))
                    continue;
                bool lacks = sub ? a.SubArm == 0 && a.SubArrivalId == 0
                    : !Rhythm.ArmTasks(ai, a).Any(t => t.WaitAt == null && GroupOf(t) is TaskForce g && !Submarines(g))
                      && !ai.Arrivals.Any(x => x.AttackId == a.Id && !x.Sent && x.Id != a.SubArrivalId);
                string region = Rhythm.RegionKey(_state, his.Position);
                if (!lacks || Rhythm.Quiet(_state, ai, region) || !(ai.Rhythm.Pace.TryGetValue(region, out RegionPace p) && p.Group(his.Id) is HisGroup at))
                    continue;
                var arms = ArmsFor(view, ai, p, at, his, new List<TaskForce> { group }, a, 1);
                if (arms.Count == 0)
                    continue;
                var hisById = ai.Rhythm.Pace.Values.SelectMany(x => x.Groups).GroupBy(g => g.Id).ToDictionary(g => g.Key, g => g.First());
                if (SendArms(ai, p, at, his, a, false, hisById, arms) == 0)
                    continue;
                Rhythm.Known(ai.Rhythm, _state.Now, group.Id, his.Id, KnownMove.AttackStep);
                return true;
            }
            return false;
        }

        // (D1: "raids his nearest trunk (Commander.LaneRaid, through the gate at the lane, held 48 h)") The nearest of his trunks not raided
        // already that `group` can sail to and back (CanReach: no other reach), not in Back's quiet, through the gate at it: a lane raid held
        // Rhythm.RaiderStayHours once there.
        private bool RaidLane(SideView view, SideAiState ai, TaskForce group)
        {
            if (!(EnemyTrunks(view) is List<Lane> trunks))
                return false;
            foreach (Lane trunk in trunks.OrderBy(t => GeoPoint.DistanceNm(t.Center, group.Position)).ThenBy(t => t.Key, System.StringComparer.Ordinal))
            {
                string lane = LaneRaid + ":" + trunk.Key;
                if (ai.Tasks.OfType<LaneTask>().Any(l => l.Lane == lane) || Rhythm.Quiet(_state, ai, Rhythm.RegionKey(_state, trunk.Center))
                    || Spurned(ai, group, lane) || !CanReach(view, group, trunk.Center) || !Paced(ai, group, trunk.Center))
                    continue;
                if (AssignBox(ai, group, LaneRaid, trunk.Key, trunk.Name, trunk.Center, GeoPoint.BearingDeg(group.Position, trunk.Center), LaneBarrierNm / 2, Rhythm.RaiderStayHours) == null)
                    continue;
                Paced(ai, group, trunk.Center, commit: true);
                Rhythm.Known(ai.Rhythm, _state.Now, group.Id, 0, KnownMove.LaneStep);
                return true;
            }
            return false;
        }

        // (D1: "If weakened, it falls back to a StationTask with a new FallBack flag (not a Filler) within DefendingNm (100 nm) of its nearest
        // base under its fighters") Of its side's bases nearest first, the first with a point at sea half DefendingNm out towards it, within
        // DefendingNm of the base, under its fighters (UnderOurFighters): it holds there until he holds nothing on it or Rhythm.FallBackHours.
        // None: as today.
        private void FallBack(SideView view, SideAiState ai, TaskForce group)
        {
            foreach (BaseDefinition b in view.Bases.OrderBy(b => GeoPoint.DistanceNm(At(b), group.Position)).ThenBy(b => b.id, System.StringComparer.Ordinal))
            {
                GeoPoint at = At(b);
                GeoPoint toward = GeoPoint.DistanceNm(at, group.Position) > DefendingNm / 2 ? GeoPoint.Offset(at, GeoPoint.BearingDeg(at, group.Position), DefendingNm / 2) : group.Position;
                if (_orders.Nav == null || !_orders.Nav.TrySnapToSea(toward, out GeoPoint sea) || GeoPoint.DistanceNm(sea, at) > DefendingNm || !UnderOurFighters(view, sea))
                    continue;
                Assign(ai, new StationTask { MoverId = group.Id, AnchorId = b.id, Point = sea, FallBack = true, Until = _state.Now.AddHours(Rhythm.FallBackHours) });
                Drop(group);
                Rhythm.Known(ai.Rhythm, _state.Now, group.Id, 0, KnownMove.FallBackStep);
                return;
            }
        }

        // (D3) A beaten group of the game master's side (RhythmState.BeatenAt) on its way home that he holds anything on.
        private bool Limping(SideAiState ai, TaskForce group, AiTask task) =>
            !ForPlayer && _rhythm != null && Rhythm.RunsFor(_state, ai.SideId) && ai.Rhythm.BeatenAt.ContainsKey(group.Id)
            && task is ReturnTask or InterceptTask { Homeward: true } or StationTask { Homeward: true } && _rhythm.HeHolds(group);

        // (D3: any chaser, 1 in 3) Each beaten group of the side at sea on its way home: his surface groups
        // within Rhythm.LimpNm of it, their gap kept at each plan (RhythmState.LimpGap); his chaser (nearer than at the last plan, or his route
        // ending within Rhythm.LimpRouteEndNm of it) gets a fresh group sent at it, at a peak in his region always, else on the rescue's roll
        // (made once, the minute he is first found its chaser, saved), whatever his strength: of the side's free groups the share sends within
        // InterceptReachNm of him, the nearest that can sail there and back, under his group's top and the region's, through the gate with
        // `rescue` (Back's quiet passed). One a pair.
        private void Rescues(SideView view, SideAiState ai)
        {
            if (ForPlayer || _rhythm == null || !Rhythm.RunsFor(_state, ai.SideId) || !Rhythm.Paced(_state))
                return;
            RhythmState r = ai.Rhythm;
            List<TaskForce> fleet = null;
            // (The pairs (a beaten group of the side, a group of his near it) with his own command's first in
            // Career, else by the beaten group's id and his.)
            var pairs = new List<(int BeatenId, TaskForce Beaten, TaskForce His)>();
            foreach (int beatenId in r.BeatenAt.Keys.OrderBy(k => k).ToList())
            {
                if (!(_state.TaskForces.FirstOrDefault(t => t.Id == beatenId) is TaskForce beaten) || !beaten.AtSea
                    || !(ai.TaskOf(beatenId) is ReturnTask or InterceptTask { Homeward: true } or StationTask { Homeward: true }))
                    continue;
                foreach (TaskForce his in _state.TaskForces.Where(t => _state.IsPlayerSide(t.SideId) && t.AtSea && t.Convoy == null && t.Ships.Count > 0 && !Submarines(t)
                                                                    && GeoPoint.DistanceNm(t.Position, beaten.Position) <= Rhythm.LimpNm).OrderBy(t => t.Id))
                    pairs.Add((beatenId, beaten, his));
            }
            // ((P9) The rescue rolls made at each chaser of his in this plan, in the pairs' order: each
            // pair's own roll (Rhythm.RescueKey's `n`).)
            var rolledAt = new Dictionary<int, int>();
            foreach (var (beatenId, beaten, his) in pairs.OrderBy(x => Rhythm.MineGroup(r, x.His.Id) ? 0 : 1).ToList())
            {
                {
                    string key = $"{beatenId}:{his.Id}";
                    double nm = GeoPoint.DistanceNm(his.Position, beaten.Position);
                    bool known = r.LimpGap.TryGetValue(key, out LimpGap gap);
                    if (!known)
                        r.LimpGap[key] = gap = new LimpGap { BeatenId = beatenId, HisId = his.Id, Nm = nm };
                    bool routeEnds = his.Route.Count > 0 && GeoPoint.DistanceNm(his.Route[his.Route.Count - 1].Point, beaten.Position) <= Rhythm.LimpRouteEndNm;
                    bool chaser = known && nm < gap.Nm - 1e-6 || routeEnds;
                    gap.Nm = nm;
                    if (!chaser || gap.SentId != 0)
                        continue;
                    string region = Rhythm.RegionKey(_state, his.Position);
                    bool peak = Rhythm.PeakOn(_state, ai, region);
                    if (!gap.Rolled)
                    {
                        gap.Rolled = true;
                        gap.ChaserAt = _state.Now;
                        int n = rolledAt[his.Id] = (rolledAt.TryGetValue(his.Id, out int made) ? made : 0) + 1;
                        gap.Rescue = Rhythm.RescueRoll(_state, ai.SideId, Rhythm.RescueKey(r, beatenId, his.Id, n), Rhythm.Of(_state).Counter);
                    }
                    if (!peak && !gap.Rescue || !(r.Pace.TryGetValue(region, out RegionPace p) && p.Group(his.Id) is HisGroup at))
                        continue;
                    fleet ??= Fleet(view);
                    foreach (TaskForce group in fleet.Where(t => t.Id != beatenId && GeoPoint.DistanceNm(t.Position, his.Position) <= InterceptReachNm
                                                                 && ShareSends(_state, _catalog, ai, t) && Free(ai, t) && !Beaten(ai, t) && !r.BeatenAt.ContainsKey(t.Id)
                                                                 && !Evaded(t, his.Id) && !InterceptTask.GaveUp(ai, _state, t.Id, his.Id) && !FarFromHome(t, his.Position)
                                                                 && CanReach(view, t, his.Position))
                                 .OrderBy(t => GeoPoint.DistanceNm(t.Position, his.Position)).ThenBy(t => t.Id).ToList())
                    {
                        if (!SendCounted(ai, p, at, his, group, Leashed(new InterceptTask { MoverId = group.Id, TargetId = his.Id, Why = "meeting the enemy's chaser" }, group), rescue: true))
                            continue;
                        (gap.SentId, gap.SentAt, gap.Peak) = (group.Id, _state.Now, peak);
                        break;
                    }
                }
            }
        }

        // (D4: his own cripples, sometimes) Each cripple of his (RhythmState.Cripples) at the first plan when his route ends at a
        // base of his or his mission is ReturnToPort: one roll at the Counter share (his task force, the battle's time). On it, where a field of
        // the side reaches him (Rhythm.RaidHours) and he is worth a raid (Worth): a counter raid by StrikeAt's rules (a spotter first, the day's
        // limits of counter raids; barred, it waits for a later plan); else one free group in reach by SendToShare's checks on a chase that ends
        // Rhythm.CrippleStopNm from his base (InterceptTask.StopNearHisBaseNm). Nothing inside that distance, nothing in Back's quiet where he is.
        private void Cripples(SideView view, SideAiState ai)
        {
            if (ForPlayer || _rhythm == null || !Rhythm.RunsFor(_state, ai.SideId) || !Rhythm.Paced(_state))
                return;
            RhythmState r = ai.Rhythm;
            List<TaskForce> fleet = null;
            // ((P4: nothing per step) A cripple's chase over at the plan once he is within its StopNearHisBaseNm of his
            // base, as a chase ended at sea: its route dropped, its job done (a known group's next mission at the next plan).)
            foreach (InterceptTask chase in ai.Tasks.OfType<InterceptTask>().Where(t => t.StopNearHisBaseNm > 0 && !t.Homeward).ToList())
            {
                // ((P4: never closer than 150 nm, between plans too) Ended once he is inside it now or
                // will be at the next plan (his reckoned place a plan on, Rhythm.Reckoned), so the follower never closes on him inside it.)
                TaskForce followed = _state.Mover(chase.TargetId) as TaskForce;
                if (!Rhythm.NearHisBase(_state, followed, chase.StopNearHisBaseNm)
                    && !(followed != null && Rhythm.NearHisBase(_state, followed, chase.StopNearHisBaseNm, Rhythm.Reckoned(followed, CampaignAI.PlanEveryHours))))
                    continue;
                ai.Tasks.Remove(chase);
                if (GroupOf(chase) is TaskForce follower && follower.AtSea)
                {
                    follower.Route.Clear();
                    follower.DestinationPortId = null;
                    Rhythm.MarkJobDone(_state, ai, follower, chase.TargetId);
                }
            }
            // (His own command's cripples first in Career.)
            foreach (Cripple c in r.Cripples.OrderBy(c => Rhythm.MineGroup(r, Rhythm.Recorded(_state, c.TaskForceId, c.LeadHullId)?.Id ?? 0) ? 0 : 1).ToList())
            {
                if (c.Rolled && (!c.Follow || c.GroupId != 0 || c.RaidFlown != default))
                    continue;
                TaskForce his = Rhythm.Recorded(_state, c.TaskForceId, c.LeadHullId);
                if (his == null || !his.AtSea || his.Ships.Count == 0)
                    continue;
                if (!c.Rolled)
                {
                    bool home = his.DestinationPortId is string port && _state.OwnerOf(port) == his.SideId || his.Mission?.Kind == MissionKind.ReturnToPort;
                    if (!home)
                        continue;
                    c.Rolled = true;
                    c.Follow = Rhythm.CrippleRoll(_state, ai.SideId, c.TaskForceId, c.BattleAt, Rhythm.Of(_state).Counter);
                    if (!c.Follow)
                        continue;
                }
                string region = Rhythm.RegionKey(_state, his.Position);
                if (Rhythm.Quiet(_state, ai, region) || Rhythm.NearHisBase(_state, his, Rhythm.CrippleStopNm)
                    || Rhythm.NearHisBase(_state, his, Rhythm.CrippleStopNm, Rhythm.Reckoned(his, CampaignAI.PlanEveryHours)))
                    continue;
                KnownEnemy enemy = view.Enemies.FirstOrDefault(e => e.MoverId == his.Id);
                if (c.How == null)
                    c.How = enemy != null && Worth(enemy) && _rhythm.RaidHours(ai.SideId, his.Position) != null ? "raid" : "group";
                if (c.How == "raid")
                {
                    // ((P4: never closer than 150 nm, where the bombers meet him too) Where he will be when the raid is
                    // over him (his reckoned place after its ready-up and flight, Rhythm.RaidHours) outside CrippleStopNm too.)
                    if (_rhythm.RaidHours(ai.SideId, his.Position) is double flight && Rhythm.NearHisBase(_state, his, Rhythm.CrippleStopNm, Rhythm.Reckoned(his, flight)))
                        continue;
                    if (enemy != null && StrikeAt(view, ai, enemy, spaced: true, counter: true))
                        c.RaidFlown = _state.Now;
                    continue;
                }
                if (!(r.Pace.TryGetValue(region, out RegionPace p) && p.Group(his.Id) is HisGroup at))
                    continue;
                // ((P4: nothing rebuilt per candidate) The fleet made once a call, as Rescues keeps it.)
                fleet ??= Fleet(view);
                foreach (TaskForce group in fleet.Where(t => GeoPoint.DistanceNm(t.Position, his.Position) <= InterceptReachNm && ShareSends(_state, _catalog, ai, t)
                                                                   && Free(ai, t) && !Beaten(ai, t) && !Evaded(t, his.Id) && !InterceptTask.GaveUp(ai, _state, t.Id, his.Id)
                                                                   && !FarFromHome(t, his.Position) && CanReach(view, t, his.Position))
                             .OrderBy(t => GeoPoint.DistanceNm(t.Position, his.Position)).ThenBy(t => t.Id).ToList())
                {
                    InterceptTask chase = Leashed(new InterceptTask { MoverId = group.Id, TargetId = his.Id, Why = "following a damaged enemy force", StopNearHisBaseNm = Rhythm.CrippleStopNm }, group);
                    if (!SendCounted(ai, p, at, his, group, chase, rescue: false))
                        continue;
                    c.GroupId = group.Id;
                    break;
                }
            }
        }
    }
}
