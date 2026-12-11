using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P4, package D: a known group whose job is done, after a fight) After the fight and known groups, the rhythm's records and rules (the
    // commander's passes: AI/CommanderKnown). Only for a side the game master runs for after its takeover (RunsFor), never ForPlayer:
    // - (D1) A known group whose job is done: its attacking chase over at sea (MarkJobDone: InterceptTask.End, AfterBattleOrders' winners, a timed
    //   attack ended), seen to at the next plan (RhythmState.JobDone); its moves kept (KnownMoves) for the long run and P7.
    // - (D2) The shadow: ShadowNm (the pair's contact range plus ShadowSlackNm) from him on its own bearing (ShadowPoint), clear of his other
    //   movers by the same plus; the pairs it shadows (RhythmState.ShadowPairs, rebuilt at each plan, saved) never open a fight from the side's
    //   knowledge (Shadowing, Battles.EnemySees); while it holds him it is a raid's scout (ShadowHolds).
    // - (D3) A beaten group limping home: its chasers by the gap at the last plan (RhythmState.LimpGap), the rescue's roll saved there.
    // - (D4) His cripples (RhythmState.Cripples, from AfterBattle), followed in the Counter share, never within CrippleStopNm of his base.
    internal sealed partial class Rhythm
    {
        // ((D1, "Numbers chosen by the plan" 11) Strong: its live strength at least StrongShare of its strength as built and no ship damaged
        // HalfDamage or more; it shadows at most ShadowHours; a weakened one falls back at most FallBackHours. (D1) His task force to shadow
        // within KnownReachNm. (D2) The shadow's slack outside his contact range. (D3) A chaser within LimpNm of the limping group, or whose
        // route ends within LimpRouteEndNm of it. (D4) A cripple's chase ends CrippleStopNm from his base; its record kept CrippleKeepHours.)
        public const double StrongShare = 0.8, HalfDamage = 0.5, ShadowHours = 12, FallBackHours = 48, KnownReachNm = 300, ShadowSlackNm = 10,
                            LimpNm = 300, LimpRouteEndNm = 50, CrippleStopNm = Cast.ClearNm, CrippleKeepHours = 48;

        // --- D1: the job done ------------------------------------------------------------------------------------------------------------

        // The game master's attacking chase of `targetId` (one of his movers) by `group` over at sea, the group free and needing no port: its job
        // done, seen to at the side's next plan (Commander.KnownGroups). Only for a side the rhythm runs for; never the player's commanders.
        internal static void MarkJobDone(CampaignState state, SideAiState ai, TaskForce group, int targetId)
        {
            if (ai == null || group == null || !group.AtSea || !(state.Mover(targetId) is Mover target) || !state.IsPlayerSide(target.SideId)
                || group.SideId != ai.SideId || !RunsFor(state, ai.SideId))
                return;
            // ((Standing-patrol boats go back to their patrol after) A submarine group of a campaign.json standing patrol gets no known
            // group's mission: its patrol is given back (Commander.Home, AssignStandingPatrols). (Boats only: a surface patrol force (East Asia's Missile Cruiser Brigade) keeps D1 (shadow, lane raid, attack).
            // The catalogue the simulation sets (CommandTree.Catalog); without one, no exemption.)
            if (state.Command?.Catalog is IUnitCatalog catalog && group.Ships.Count > 0 && group.Ships.All(h => catalog.IsSubmarine(h.UnitIni))
                && state.Definition.patrols.Any(p => p.force == group.Name))
                return;
            ai.Rhythm.JobDone[group.Id] = state.Now;
        }

        // ((Every counter takes his own command's groups first) Whether his task force `hisId` is of his
        // own command in Career (HisGroup.Mine, set by Measure in Career alone): the records the commander serves (Cripples, Rescues,
        // ReturnStrikes) are served his command's first, in their own order otherwise.)
        internal static bool MineGroup(RhythmState r, int hisId)
        {
            if (hisId == 0)
                return false;
            foreach (RegionPace p in r.Pace.Values)
                if (p.Group(hisId) is HisGroup g)
                    return g.Mine;
            return false;
        }

        // A known group's move (KnownMoves): shadow, attack (joined a timed attack), lane (raids his lane), fallback.
        internal static void Known(RhythmState r, DateTime now, int groupId, int hisId, string step) =>
            r.KnownMoves.Add(new KnownMove { GroupId = groupId, HisId = hisId, At = now, Step = step });

        // (D1: "raids his nearest trunk (Commander.LaneRaid, through the gate at the lane, held 48 h)") A known group's lane raid (its move kept
        // when the box was given) before it reaches its station: held all the same (Commander.HoldsLane), RaiderStayHours at most; once there,
        // RaiderHeld's own 48 h.
        internal static bool KnownLane(SideAiState ai, LaneTask lane, DateTime now) =>
            lane.Kind == Commander.LaneRaid && lane.OnStationSince == default && (now - lane.Since).TotalHours < RaiderStayHours
            && ai.Rhythm.KnownMoves.Any(m => m.GroupId == lane.MoverId && m.Step == KnownMove.LaneStep && m.At == lane.Since);

        internal static bool Shadowed(RhythmState r, int groupId, DateTime now) =>
            r.KnownMoves.Any(m => m.GroupId == groupId && m.Step == KnownMove.ShadowStep && (now - m.At).TotalHours < ShadowHours + CampaignAI.PlanEveryHours);

        // (D1: "strong (its live strength, UnitRatings.Hull summed, at least 0.8 of its strength as built, UnitRatings.Built, and no ship with
        // Hull.Damage of half or more)") Whether `group` is strong.
        internal bool Strong(TaskForce group)
        {
            if (group.Ships.Any(h => h.Damage >= HalfDamage - 1e-9))
                return false;
            double live = group.Ships.Sum(h => UnitRatings.Sum(UnitRatings.Hull(_catalog, h)));
            double built = group.Ships.Sum(h => UnitRatings.Sum(UnitRatings.Built(_catalog, h)));
            return built <= 0 || live >= StrongShare * built - 1e-9;
        }

        // --- D2: the shadow ---------------------------------------------------------------------------------------------------------------

        // (D2: "the pair's contact range for the waters there (ContactRanges.ContactNm, 120 nm with a carrier) plus 10 nm") The shadow's distance
        // from `his` for `group` at `at`.
        // ((1.0.4 contact rings) The pair's contact range is the larger of their two rings at their settings (ContactRings.PlanningNm).)
        internal double ShadowNm(TaskForce his, TaskForce group, GeoPoint at)
        {
            Geo.NavGrid nav = _context?.Orders?.Nav;
            double t = nav == null ? 1 : ContactRings.WatersT(nav.CoastDistanceNm(at));
            return ContactRings.PlanningNm(_catalog, his, group, t) + ShadowSlackNm;
        }

        // (D2) The shadow's point now: ShadowNm from him on its own bearing (HoldBearing: the bearing from him to the group when first set), the
        // nearest bearing to it on open water, outside the corridor and clear of every other mover of his by the common gate at plus ShadowSlackNm. Set on the chase
        // (HoldBearing, HoldAt); null: none.
        // ((1.0.5, A3: too weak even together, they shadow it) `allied`: a shadow of his side's AI commanders
        // (Commander.Converges) on one of the game master's groups: "his" movers the other sides' (ClearOfHim), no corridor (the game master's
        // fairness to the player: Hold). The battle's exemption (Shadowing) stays the game master's alone. False: as before.)
        internal GeoPoint? ShadowPoint(TaskForce his, TaskForce group, InterceptTask chase, bool allied = false)
        {
            double want = chase.HoldBearing ?? GeoPoint.BearingDeg(his.Position, group.Position);
            bool carrier = Carrier(group);
            int steps = (int)Math.Ceiling(180 / BearingStepDeg);
            for (int step = 0; step <= steps; step++)
                foreach (int sign in step == 0 ? new[] { 1 } : new[] { 1, -1 })
                {
                    double bearing = want + sign * step * BearingStepDeg;
                    double nm = ShadowNm(his, group, his.Position);
                    GeoPoint p = GeoPoint.Offset(his.Position, bearing, nm);
                    double there = ShadowNm(his, group, p);
                    if (there > nm)
                        p = GeoPoint.Offset(his.Position, bearing, there);
                    // ((P4: the corridor rule, never between him and his nearest base) Outside the corridor as
                    // the hold ring's points are (InCorridor).)
                    if (_cast.WaterRefusal(p, Submarines(group)) != null || !ClearOfHim(p, carrier, ShadowSlackNm, his, allied ? group : null) || !allied && InCorridor(p, his))
                        continue;
                    chase.HoldBearing = ((bearing % 360) + 360) % 360;
                    chase.HoldAt = p;
                    return p;
                }
            return null;
        }

        // (D2: "While it holds him it is a raid's scout (StrikeAt's spotter test passes for that target)") A shadow of the side's at `hisId` within
        // its distance plus RingSlackNm of him.
        // ((No per-candidate work) The side's shadows by his task force they shadow, made once a minute of the game
        // and side (the plan's KnownGroups, which makes this plan's shadows, runs before any raid of the plan); then only the distance test.
        // Not RhythmState.ShadowPairs itself: that set is made at the end of the plan, so a shadow made at this plan would be missing from it.)
        private readonly Dictionary<int, List<TaskForce>> _shadowsOf = new Dictionary<int, List<TaskForce>>();
        private DateTime _shadowsAt = DateTime.MinValue;
        private string _shadowsSide;

        internal bool ShadowHolds(SideAiState ai, int hisId)
        {
            if (!(_state.Mover(hisId) is TaskForce his) || !his.AtSea)
                return false;
            if (_shadowsAt != _state.Now || _shadowsSide != ai.SideId)
            {
                _shadowsOf.Clear();
                _shadowsAt = _state.Now;
                _shadowsSide = ai.SideId;
                foreach (AiTask t in ai.Tasks)
                    if (t is InterceptTask { Shadow: true, Homeward: false } s && _state.Mover(s.MoverId) is TaskForce group)
                    {
                        if (!_shadowsOf.TryGetValue(s.TargetId, out List<TaskForce> list))
                            _shadowsOf[s.TargetId] = list = new List<TaskForce>();
                        list.Add(group);
                    }
            }
            if (!_shadowsOf.TryGetValue(hisId, out List<TaskForce> shadows))
                return false;
            // (Still his shadow now: one retasked or sent home later in the same minute is no scout.)
            foreach (TaskForce group in shadows)
                if (group.AtSea && ai.TaskOf(group.Id) is InterceptTask { Shadow: true, Homeward: false } still && still.TargetId == hisId
                    && GeoPoint.DistanceNm(group.Position, his.Position) <= ShadowNm(his, group, his.Position) + RingSlackNm)
                    return true;
            return false;
        }

        private static long PairKey(int shadowId, int hisId) => (long)shadowId * 1000003L + hisId;

        // (D2: "read from a set of (shadow, his task force) pairs rebuilt at the plan, never a scan of ai.Tasks per pair and step") The side's
        // shadows and his task forces they shadow, made at the end of its plan (Commander.Plan), saved with it.
        internal static void BuildShadows(SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            r.ShadowPairs.Clear();
            r.ShadowSet = null;
            foreach (AiTask t in ai.Tasks)
                if (t is InterceptTask { Shadow: true, Homeward: false } s && !r.ShadowPairs.Contains(PairKey(s.MoverId, s.TargetId)))
                    r.ShadowPairs.Add(PairKey(s.MoverId, s.TargetId));
        }

        // (D2: "Battles.CanMeet's enemy half is false for that pair while the shadow lasts") Whether the side's group `shadowId` shadows his
        // `hisId` (the set of the side's last plan).
        // ((P4) Read from the set (RhythmState.ShadowSet), made anew when the list differs in size.)
        public static bool Shadowing(CampaignState state, string sideId, int shadowId, int hisId)
        {
            if (sideId == null || !state.AiSides.TryGetValue(sideId, out SideAiState ai) || ai == null || ai.Rhythm.ShadowPairs.Count == 0)
                return false;
            RhythmState r = ai.Rhythm;
            if (r.ShadowSet == null || r.ShadowSet.Count != r.ShadowPairs.Count)
                r.ShadowSet = new HashSet<long>(r.ShadowPairs);
            return r.ShadowSet.Contains(PairKey(shadowId, hisId));
        }

        // --- D4: his cripples ---------------------------------------------------------------------------------------------------------------

        // (D4: "the chase ends 150 nm from his nearest base and from the base his route ends at") Whether `his` is within `nm` of a base of his
        // side or of the base his route ends at. ((P4) `at`: where he will be (a raid's meeting point), else where he is.)
        internal static bool NearHisBase(CampaignState state, TaskForce his, double nm, GeoPoint? at = null)
        {
            if (his == null)
                return false;
            GeoPoint where = at ?? his.Position;
            if (his.DestinationPortId is string end && state.Base(end) is BaseDefinition dest && GeoPoint.DistanceNm(state.Position(dest), where) <= nm)
                return true;
            foreach (BaseDefinition b in state.Definition.bases)
                if (state.OwnerOf(b.id) == his.SideId && GeoPoint.DistanceNm(state.Position(b), where) <= nm)
                    return true;
            return false;
        }

        // (D4: "one roll at the Counter share (task force, battle time)") The cripple's roll.
        public static bool CrippleRoll(CampaignState state, string sideId, int hisId, DateTime battleAt, double share) =>
            new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:cripple:{hisId}:{battleAt:yyyyMMddHHmm}")).NextDouble() < share;

        // (D3: "a roll at the Counter share (beaten group, chaser, the minute it is first found)") The rescue's roll.
        public static bool RescueRoll(CampaignState state, string sideId, int beatenId, int chaserId, double share) =>
            RescueRoll(state, sideId, $"{beatenId}:{chaserId}", share);

        // ((P9) The rescue roll by its key: for a chaser of his command in Career (RescueKey) his group's id
        // alone with the minute, since the beaten group's id comes from the side-wide count (CampaignState.NextId) every allied delivery moves.)
        public static bool RescueRoll(CampaignState state, string sideId, string key, double share) =>
            new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:rescue:{key}:{state.Now:yyyyMMddHHmm}")).NextDouble() < share;

        // The rescue roll's key: "h:<his id>" for a chaser of his command in Career, else "<beaten id>:<chaser id>" as before (outside Career,
        // an ally's chase, Cast.HisOwnNumbering off).
        // ((P9: no chance may change) `n`: the beaten group's place among those his chaser is first found
        // chasing in this plan (Commander.Rescues counts them in the order of its pairs: by the beaten groups' ids, whose order no allied
        // delivery changes), so each pair has its own roll, as each had with the beaten group's id: "h:<his id>" for the first, "h:<his id>:<n>"
        // for the next. Switch Rhythm.OwnRollEach.)
        internal static string RescueKey(RhythmState r, int beatenId, int chaserId, int n = 1) =>
            Cast.HisOwnNumbering && MineGroup(r, chaserId) ? (n <= 1 || !OwnRollEach ? $"h:{chaserId}" : $"h:{chaserId}:{n}") : $"{beatenId}:{chaserId}";

        // (Measure) The records of package D their hours: a job done not seen to within two plans, his cripples CrippleKeepHours, the limping
        // groups' gaps while they limp, the known groups' moves AmbushKeepHours.
        private void ForgetKnown(RhythmState r)
        {
            foreach (int gone in r.JobDone.Where(j => (_state.Now - j.Value).TotalHours > 2 * CampaignAI.PlanEveryHours + 1e-9).Select(j => j.Key).ToList())
                r.JobDone.Remove(gone);
            r.Cripples.RemoveAll(c => (_state.Now - c.BattleAt).TotalHours >= CrippleKeepHours);
            foreach (string gone in r.LimpGap.Where(l => !r.BeatenAt.ContainsKey(l.Value.BeatenId)).Select(l => l.Key).ToList())
                r.LimpGap.Remove(gone);
            r.KnownMoves.RemoveAll(m => (_state.Now - m.At).TotalHours >= AmbushKeepHours);
        }
    }

    // (Rework P4, D1) One move of a known group of the side (RhythmState.KnownMoves): its group, his task force (0: none), when, and which step.
    internal sealed class KnownMove
    {
        public const string ShadowStep = "shadow", AttackStep = "attack", LaneStep = "lane", FallBackStep = "fallback";
        public int GroupId, HisId;
        public DateTime At;
        public string Step;
    }

    // (Rework P4, D3) A beaten group of the side limping home and one of his surface groups near it (RhythmState.LimpGap, keyed "<beaten>:<his>"):
    // how far apart at the last plan (Nm); whether he was found its chaser and when (ChaserAt), the rescue's roll then (Rolled, Rescue: never
    // rolled again for the pair), and the group sent at him (SentId, SentAt; 0 none).
    internal sealed class LimpGap
    {
        public int BeatenId, HisId, SentId;
        public double Nm;
        public bool Rolled, Rescue, Peak;
        public DateTime ChaserAt, SentAt;
    }

    // (Rework P4, D4) A task force of his that lost a ship in a battle (RhythmState.Cripples, from Rhythm.AfterBattle): his task force, its lead
    // hull, when; whether its roll was made (at the first plan its route ends at a base of his), the roll, how it is followed ("raid", "group",
    // null: not yet or not at all) and by which group, and when the raid flew.
    internal sealed class Cripple
    {
        public int TaskForceId, LeadHullId, GroupId;
        public DateTime BattleAt, RaidFlown;
        public bool Rolled, Follow;
        public string How;
    }
}
