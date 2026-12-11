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
    // (Rework N4: the AI reacts. It watches its own lanes: cover below 50 %, an ASW or hunter group
    // below 30 %, rerouting or raising its escort level if a lane stays cut. It also sends its subs and bombers against the player's trunks.)
    // The AI's supply lanes: its own lanes' qualities (Sim/Lanes weighs them from its units' contacts, SideView.Sensed, no cheating) and its
    // view's enemies, ((Rework P1) the truth for the enemy's commanders, Intel/Knowledge.Truth); the enemy's lanes, which both sides see.
    // - Lane watch (LaneWatch, each round), on each of its lanes' weakest segment (a trunk once, however many lanes run through it):
    //   - under CoverBelow (50 %): a warship group covers it (CoverLaneTask: on station along the segment, a Cover lane order as the
    //     player's, Missions.CoverLane): of the free groups fit for a mission within LaneCoverReachNm that can sail there and back, the
    //     nearest (patrol craft only near home, FarFromHome; a capital group last), a group whose template lists "escort" preferred
    //     (Prefer). MaxLaneCovers at once. The cover is let go (Released) once its segment is secure again (Lanes.SecureAt) with no
    //     submarine nor surface group known there; that segment isn't covered again for LaneCoverRespiteHours unless it is cut (the
    //     hysteresis: covered under 50 %, let go at 70 % with the threat gone);
    //   - under HuntBelow (Lanes.InterdictedBelow, 30 %): the threats it knows there (its own contacts on submarines and surface groups
    //     in the segment's corridor, seen within the lanes' window, RouteDanger.KnownHours on the map's time) hunted, MaxLaneHunters at
    //     once: a contact fresh enough to chase (Fresh) by an ASW group for a submarine (patrol aircraft first where they can meet it,
    //     AirHunts) or a group strong enough (InterceptShare of its strength) for a surface group (InterceptTask, LaneHuntWhy); an older
    //     one searched by an ASW group, a box over where it was seen for HuntHours (LaneTask.Hunt, as a lead's: HuntLeads);
    //   - cut (under 30 %) for CutHours or more: the lane rerouted when another depot of its side can supply its base by a way clear of
    //     the cut (Reroute; at most once a lane in RerouteRespiteDays), else its escort raised a step (Light, then Strong), at the same
    //     costs as the player's (LaneAttrition.SetEscortLevel), one change a lane each EscortEveryHours, its escorts' daily cost kept
    //     within EscortIncomeShare of its income and its points in hand; on a trunk one lane pays (the best level of a segment's lanes
    //     counts). A lane secure for StandDownHours has its escort lowered a step (the points saved), and escorts past the budget (its
    //     income fell) are lowered, the dearest of its securest lanes first.
    //   - its side's strain red for StrainRedHours: merchant tonnage bought as the player buys it (BuyTonnage), once a day at
    //     most, out of the same budget (Committed: escorts a day, purchases spread over LaneBudgetDays) and its points in hand.
    //   - its covers may be pulled for defence, reactions and invasions (FreeOrCovering), never for lower work.
    // - Its submarines' barriers (PatrolLanes) and a light surface group's raid (RaidTrunks, MaxLaneRaids at a time, LaneRaidHours there)
    //   aim at the enemy's lane segments clear of his bases (LaneClearNm), the busiest trunks first (the most lanes through them: what
    //   both sides see), where the abstract attacks (Sim/Lanes/LaneAttrition) sink his tonnage.
    internal sealed partial class Commander
    {
        public const double CoverBelow = 50, HuntBelow = Sim.Lanes.InterdictedBelow, LaneCoverReachNm = 1200, LaneHuntReachNm = 600, LaneCoverRespiteHours = 12;
        public const int MaxLaneCovers = 3, MaxLaneHunters = 2, MaxLaneRaids = 1;
        public const double CutHours = 12, EscortEveryHours = 24, StandDownHours = 48, EscortIncomeShare = 0.2;
        public const double RerouteRespiteDays = 3, RerouteGain = 30, RerouteLengthShare = 2, RerouteSampleNm = 25;
        public const double LaneRaidHours = 24;
        public const string LaneHuntWhy = "hunting a raider on our lanes", LaneRaid = "laneraid";
        // (The hunt's corridor as the lanes weigh their threats; the sea searches a round may make for reroutes.)
        public const double HuntCorridorNm = Sim.Lanes.CorridorNm + LaneNetwork.SampleNm / 2;
        public const int MaxRerouteSearches = 3;
        // (The AI buys merchant tonnage.) Its side's strain red (LaneFlow.StrainRed) for StrainRedHours: +LaneFlow.BuyShare
        // of its need for LaneFlow.BuyCost points (LaneFlow.BuyTonnage, as the player), at most once each TonnageEveryHours. The lane budget
        // (EscortIncomeShare of its income a day) is shared with the escorts over LaneBudgetDays: a purchase counts there as its cost spread
        // over those days (Committed).
        public const double StrainRedHours = 48, TonnageEveryHours = 24, LaneBudgetDays = 7;

        // The lanes of this round (set by Plan from its context; null in a context without them: then none of this).
        private Sim.Lanes _seaLanes;
        private LaneAttrition _attrition;
        private LaneFlow _flow;
        private int _rerouteSearches;

        // --- Lane watch ----------------------------------------------------------------------------------------

        private void LaneWatch(SideView view, SideAiState ai)
        {
            if (_seaLanes == null)
                return;
            bool owned = OwnsRound(ai);
            _rerouteSearches = 0;
            LaneNetwork network = _seaLanes.Network;
            List<SupplyLane> lanes = network.LanesOf(view.SideId).ToList();
            foreach (string gone in ai.LaneWatch.Keys.Where(k => lanes.All(l => l.Key != k)).ToList())
                ai.LaneWatch.Remove(gone);
            foreach (string old in ai.CoverReleased.Where(c => (_state.Now - c.Value).TotalHours >= LaneCoverRespiteHours).Select(c => c.Key).ToList())
                ai.CoverReleased.Remove(old);
            // (Each lane's record brought up to date: cut since, secure since, with the hysteresis of 30/50 for "cut".)
            var quality = new Dictionary<SupplyLane, (double Quality, LaneSegment Weakest)>();
            foreach (SupplyLane lane in lanes)
            {
                var q = _seaLanes.QualityOf(lane);
                quality[lane] = q;
                LaneWatchRecord record = WatchOf(ai, lane.Key);
                if (q.Quality < HuntBelow)
                {
                    if (record.CutSince == default)
                        record.CutSince = _state.Now;
                }
                else if (q.Quality >= CoverBelow)
                    record.CutSince = default;
                if (q.Quality >= Sim.Lanes.SecureAt)
                {
                    if (record.SecureSince == default)
                        record.SecureSince = _state.Now;
                }
                else
                    record.SecureSince = default;
            }
            ReleaseCovers(ai);
            foreach (LaneSegment segment in Weak(quality))
            {
                // (Cut: its threats hunted first, then a cover.)
                double q = _seaLanes.StateOf(segment).Quality;
                // ((1.0.1, game master takeover, package 2) On a side the game master owns its boats there were hunted before the
                // share (LaneHunts), its surface raiders left to the share: nothing more here.)
                if (q < HuntBelow && !owned)
                    HuntOnSegment(view, ai, segment);
                // ((1.0.1, game master takeover, package 1) No lane cover on a side the game master owns: CoverSegment is among the passes its
                // round never calls. ReleaseCovers above still lets an older save's covers go.)
                if (!owned)
                    CoverSegment(view, ai, segment, q);
            }
            Escorts(view, ai, lanes, quality);
            BuyTonnage(view, ai);
        }

        // Its lanes' weakest segments under CoverBelow, a trunk once, the weakest first (then the busiest).
        private List<LaneSegment> Weak(Dictionary<SupplyLane, (double Quality, LaneSegment Weakest)> quality) =>
            quality.Values.Where(q => q.Weakest != null && q.Quality < CoverBelow).Select(q => q.Weakest).Distinct()
                .OrderBy(s => _seaLanes.StateOf(s).Quality).ThenByDescending(s => s.Lanes.Count).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();

        // ((1.0.1, game master takeover, package 2: the same for boats; a surface raider of his answered by the share) On a side the
        // game master owns, the boats it knows on its cut segments (under HuntBelow) hunted in its round before the share, as LaneWatch's hunt did
        // (HuntOnSegment: its submarine part only, through the gate with the asw slack, no 100 nm bypass, counted), in LaneWatch's order.
        private void LaneHunts(SideView view, SideAiState ai)
        {
            if (_seaLanes == null)
                return;
            var quality = new Dictionary<SupplyLane, (double Quality, LaneSegment Weakest)>();
            foreach (SupplyLane lane in _seaLanes.Network.LanesOf(view.SideId))
                quality[lane] = _seaLanes.QualityOf(lane);
            foreach (LaneSegment segment in Weak(quality))
                if (_seaLanes.StateOf(segment).Quality < HuntBelow)
                    HuntOnSegment(view, ai, segment);
        }

        // What its lanes cost it a day against the budget: its escorts, and its purchases of tonnage within LaneBudgetDays spread over them.
        private double Committed(SideAiState ai, string sideId) =>
            (_attrition?.DailyCostOf(sideId) ?? 0) + (double)LaneFlow.BuyCost * ai.TonnageBought.Count(t => (_state.Now - t).TotalDays < LaneBudgetDays) / LaneBudgetDays;

        // Merchant tonnage bought when its side's strain stays red (see the constants).
        private void BuyTonnage(SideView view, SideAiState ai)
        {
            if (_flow == null)
                return;
            string side = view.SideId;
            ai.TonnageBought.RemoveAll(t => (_state.Now - t).TotalDays >= LaneBudgetDays);
            if (_flow.StrainOfSide(side) <= LaneFlow.StrainRed)
            {
                ai.StrainRedSince = default;
                return;
            }
            if (ai.StrainRedSince == default)
                ai.StrainRedSince = _state.Now;
            if ((_state.Now - ai.StrainRedSince).TotalHours < StrainRedHours
                || ai.TonnageBought.Any(t => (_state.Now - t).TotalHours < TonnageEveryHours))
                return;
            // ((1.0.1, game master takeover, package 6: free, by rule) On a side the game master owns, the same timing
            // (red StrainRedHours, then every TonnageEveryHours) tops its fleet up free and untold (LaneFlow.TopUp): no budget, no points.)
            if (OwnsRound(ai))
            {
                if (_flow.TopUp(side))
                    ai.TonnageBought.Add(_state.Now);
                return;
            }
            if (Committed(ai, side) + (double)LaneFlow.BuyCost / LaneBudgetDays > EscortBudget(side) || _state.PointsOf(side) < LaneFlow.BuyCost)
                return;
            if (_flow.BuyTonnage(side) == null)
                ai.TonnageBought.Add(_state.Now);
        }

        private static LaneWatchRecord WatchOf(SideAiState ai, string laneKey)
        {
            if (!ai.LaneWatch.TryGetValue(laneKey, out LaneWatchRecord record))
                ai.LaneWatch[laneKey] = record = new LaneWatchRecord();
            return record;
        }

        // A known threat on a segment (its own causes: a submarine or a surface group contact).
        private bool Threatened(LaneSegment segment) =>
            _seaLanes.StateOf(segment) is LaneSegmentState record && (record.SubmarineKnown || record.SurfaceKnown);

        // Its covers let go once their segment is secure and no threat is known there (the hysteresis; see the class).
        private void ReleaseCovers(SideAiState ai)
        {
            foreach (CoverLaneTask cover in ai.Tasks.OfType<CoverLaneTask>().Where(c => !c.Released))
            {
                LaneSegment segment = _seaLanes.Network.Segment(cover.SegmentId);
                if (segment == null || _seaLanes.StateOf(segment).Quality < Sim.Lanes.SecureAt || Threatened(segment))
                    continue;
                cover.Released = true;
                ai.CoverReleased[cover.SegmentId] = _state.Now;
            }
        }

        // A cover for a weak segment (see the class), if none is on it and there is room.
        private void CoverSegment(SideView view, SideAiState ai, LaneSegment segment, double quality)
        {
            List<CoverLaneTask> covers = ai.Tasks.OfType<CoverLaneTask>().Where(c => !c.Released).ToList();
            if (covers.Any(c => c.SegmentId == segment.Id) || covers.Count >= MaxLaneCovers
                || quality >= HuntBelow && ai.CoverReleased.ContainsKey(segment.Id))
                return;
            GeoPoint at = segment.Mid;
            double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, at);
            // (Never a group searching for a raider on its lanes: LaneHunting.)
            TaskForce group = Prefer(Fleet(view).Where(t => Sortie(t) && Free(ai, t) && !LaneHunting(ai, t) && _seaLanes.Warship(t) && Nm(t) <= LaneCoverReachNm && !FarFromHome(t, at)
                                                            && !Spurned(ai, t, "cover:" + segment.Id) && CanReach(view, t, at) && SeaReach(t, at))
                .OrderBy(t => KindOf(t) == GroupKind.Capital ? 1 : 0).ThenBy(Nm), EscortMissions, (head, other) => (KindOf(head) == GroupKind.Capital) == (KindOf(other) == GroupKind.Capital) && Near(Nm)(head, other));
            if (group == null)
                return;
            Drop(group);
            Assign(ai, new CoverLaneTask { MoverId = group.Id, SegmentId = segment.Id });
        }

        // A group on a search for a raider on its lanes (HuntOnSegment's box: "hunt:lane<id>").
        private static bool LaneHunting(SideAiState ai, TaskForce t) => ai.TaskOf(t.Id) is LaneTask { Kind: LaneTask.Hunt } box && box.Lane.StartsWith(LaneTask.Hunt + ":lane");

        // The threats it knows on a cut segment hunted (see the class): within the corridor as the lanes weigh them (HuntCorridorNm).
        private void HuntOnSegment(SideView view, SideAiState ai, LaneSegment segment)
        {
            // ((Rework P3, quiet boats) Its lanes' boats as its units hold them (Picture), its surface raiders as its plan knows them.)
            List<KnownEnemy> held = Picture(view);
            IEnumerable<KnownEnemy> known = held == view.Enemies ? view.Enemies
                : view.Enemies.Where(e => e.Kind != ContactKind.Submarine).Concat(held.Where(e => e.Kind == ContactKind.Submarine));
            // ((1.0.1, game master takeover, package 2) On a side the game master owns, his boats only: the surface branch below is
            // skipped there (his surface raider is the share's).)
            bool surface = !OwnsRound(ai);
            foreach (KnownEnemy enemy in known.Where(e => (e.Kind == ContactKind.Submarine || surface && e.Kind == ContactKind.Surface) && !KnownConvoy(e)
                                                                 && (view.Now - e.Seen).TotalHours * Contact.MapFactor(e.Kind) <= RouteDanger.KnownHours
                                                                 && segment.DistanceNm(e.Position, HuntCorridorNm) <= HuntCorridorNm)
                         .OrderBy(e => e.Seen).Reverse().ToList())
            {
                int hunting = ai.Tasks.Count(t => t is InterceptTask { Homeward: false } i && i.Why == LaneHuntWhy
                                                  || t is LaneTask l && l.Kind == LaneTask.Hunt && l.Lane.StartsWith(LaneTask.Hunt + ":lane"));
                if (hunting >= MaxLaneHunters)
                    return;
                string box = "lane" + enemy.MoverId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                if (ai.Tasks.Any(t => t is InterceptTask { Homeward: false } i && i.TargetId == enemy.MoverId || t is LaneTask l && l.Lane == LaneTask.Hunt + ":" + box))
                    continue;
                bool sub = enemy.Kind == ContactKind.Submarine;
                double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, enemy.Position);
                // ((Rework P3) Under its region's top: the game master's gate.)
                bool Able(TaskForce t) => Sortie(t) && Free(ai, t) && !Beaten(ai, t) && !Evaded(t, enemy.MoverId) && !InterceptTask.GaveUp(ai, _state, t.Id, enemy.MoverId)
                                          && Nm(t) <= LaneHuntReachNm && CanReach(view, t, enemy.Position) && !FarFromHome(t, enemy.Position)
                                          && Paced(ai, t, enemy.Position, asw: sub);
                if (sub)
                {
                    bool byAir = AirHunts(view, enemy.MoverId);
                    if (byAir && Fresh(view, enemy) && Launch(view, ai, AirRole.Asw, enemy.Position, 2, AirMission.Search, 0))
                        continue;
                    // (A whole ASW group or a hunter on the game master's side: SubHunter.)
                    TaskForce hunter = Prefer(Fleet(view).Where(t => SubHunter(ai, t) && Able(t)).OrderBy(Nm), HuntMissions, Nm);
                    if (hunter == null)
                        continue;
                    // ((R10) Counted under its region's top (Able's gate) only once its task is given.)
                    if (Fresh(view, enemy))
                        Assign(ai, Leashed(new InterceptTask { MoverId = hunter.Id, TargetId = enemy.MoverId, Why = LaneHuntWhy }, hunter));
                    else if (AssignBox(ai, hunter, LaneTask.Hunt, box, "a submarine on our lanes", enemy.Position, GeoPoint.BearingDeg(hunter.Position, enemy.Position), HuntBoxNm, HuntHours) == null)
                        continue;
                    Paced(ai, hunter, enemy.Position, asw: true, commit: true);
                    // (Not taken off its hunt by a cover in the same round.)
                    _reserved.Add(hunter.Id);
                }
                else
                {
                    double need = Strength(enemy) * InterceptShare;
                    TaskForce hunter = Prefer(Fleet(view).Where(t => Able(t) && Strength(t) >= need).OrderBy(Nm), InterceptMissions, Nm);
                    if (hunter == null)
                        continue;
                    if (Fresh(view, enemy))
                        Assign(ai, Leashed(new InterceptTask { MoverId = hunter.Id, TargetId = enemy.MoverId, Why = LaneHuntWhy }, hunter));
                    else if (AssignBox(ai, hunter, LaneTask.Hunt, box, "a raider on our lanes", enemy.Position, GeoPoint.BearingDeg(hunter.Position, enemy.Position), HuntBoxNm, HuntHours) == null)
                        continue;
                    Paced(ai, hunter, enemy.Position, commit: true);
                    _reserved.Add(hunter.Id);
                }
            }
        }

        // --- Escorts and reroutes ---------------------------------------------------------------------------

        // What its escorts may cost a day: EscortIncomeShare of its income (its bases' income times its side's factor, CampaignState.IncomeFactor;
        // (Rework P2) no longer by the difficulty).
        internal int EscortBudget(string sideId) =>
            (int)Math.Floor(EscortIncomeShare * Math.Round(_state.Definition.bases.Where(b => _state.OwnerOf(b.id) == sideId).Sum(b => b.income) * _state.IncomeFactor(sideId)));

        private void Escorts(SideView view, SideAiState ai, List<SupplyLane> lanes, Dictionary<SupplyLane, (double Quality, LaneSegment Weakest)> quality)
        {
            if (_attrition == null)
                return;
            if (OwnsRound(ai))
            {
                FreeEscorts(view, ai, lanes, quality);
                return;
            }
            string side = view.SideId;
            int budget = EscortBudget(side);
            bool Due(LaneWatchRecord r) => (_state.Now - r.EscortChanged).TotalHours >= EscortEveryHours;
            // (Past its budget, its income fallen: the dearest of its securest lanes a step down, one a round.)
            if (_attrition.DailyCostOf(side) > budget)
            {
                SupplyLane dearest = lanes.Where(l => LaneAttrition.LevelOf(_state, l) != EscortLevel.None)
                    .OrderByDescending(l => quality[l].Quality).ThenByDescending(l => LaneAttrition.LevelOf(_state, l)).ThenBy(l => l.Key, StringComparer.Ordinal).FirstOrDefault();
                if (dearest != null && _attrition.SetEscortLevel(dearest.Key, LaneAttrition.LevelOf(_state, dearest) - 1) == null)
                    WatchOf(ai, dearest.Key).EscortChanged = _state.Now;
            }
            // (Secure long enough: a step down.)
            foreach (SupplyLane lane in lanes.Where(l => LaneAttrition.LevelOf(_state, l) != EscortLevel.None).OrderBy(l => l.Key, StringComparer.Ordinal))
            {
                LaneWatchRecord record = WatchOf(ai, lane.Key);
                if (record.SecureSince != default && (_state.Now - record.SecureSince).TotalHours >= StandDownHours && Due(record)
                    && _attrition.SetEscortLevel(lane.Key, LaneAttrition.LevelOf(_state, lane) - 1) == null)
                {
                    record.EscortChanged = _state.Now;
                    record.SecureSince = _state.Now;
                }
            }
            // (Cut long enough: rerouted if it can be, else a step up, one lane a cut segment.)
            foreach (var cut in lanes.Where(l => WatchOf(ai, l.Key).CutSince is DateTime since && since != default && (_state.Now - since).TotalHours >= CutHours
                                                 && quality[l].Weakest != null)
                         .GroupBy(l => quality[l].Weakest).OrderBy(g => quality[g.First()].Quality).ThenBy(g => g.Key.Id, StringComparer.Ordinal).ToList())
            {
                foreach (SupplyLane lane in cut.OrderBy(l => l.Key, StringComparer.Ordinal).ToList())
                {
                    // (A way looked for at most once a day a lane: each is a search of the sea.)
                    LaneWatchRecord record = WatchOf(ai, lane.Key);
                    if ((_state.Now - record.Rerouted).TotalDays < RerouteRespiteDays || (_state.Now - record.RerouteTried).TotalHours < EscortEveryHours)
                        continue;
                    record.RerouteTried = _state.Now;
                    if (Reroute(view, ai, lane, quality[lane].Quality))
                        record.Rerouted = _state.Now;
                }
                // (The lanes still through it, not rerouted just now: the one paying most already, a step up, unless one of them changed
                // its escorts lately.)
                List<SupplyLane> through = cut.Where(l => WatchOf(ai, l.Key).Rerouted != _state.Now).ToList();
                SupplyLane payer = through.OrderByDescending(l => LaneAttrition.LevelOf(_state, l)).ThenBy(l => l.Key, StringComparer.Ordinal).FirstOrDefault();
                if (payer == null || through.Any(l => !Due(WatchOf(ai, l.Key))))
                    continue;
                EscortLevel level = LaneAttrition.LevelOf(_state, payer);
                if (level == EscortLevel.Strong)
                    continue;
                EscortLevel next = level + 1;
                int extra = LaneAttrition.CostOf(next) - LaneAttrition.CostOf(level);
                if (Committed(ai, side) + extra > budget || _state.PointsOf(side) < extra)
                    continue;
                if (_attrition.SetEscortLevel(payer.Key, next) == null)
                    WatchOf(ai, payer.Key).EscortChanged = _state.Now;
            }
        }

        // ((1.0.1, game master takeover, package 6: free, by rule, light only while a route is cut: a route cut
        // 12 h gets a light escort, gone after 48 h safe, never strong, free) The escorts of a side the game master owns, by rule and free
        // (LaneAttrition.SetEscortLevel `free`: nothing paid, nothing told; LaneAttrition.Free counts none in its costs): an older save's Strong
        // down to Light; a Light lane secure for StandDownHours (48 h) stood down to None; a lane cut (under HuntBelow) for CutHours (12 h)
        // rerouted first as before, and each one still through its cut segment given Light. One change a lane each EscortEveryHours, as before.
        private void FreeEscorts(SideView view, SideAiState ai, List<SupplyLane> lanes, Dictionary<SupplyLane, (double Quality, LaneSegment Weakest)> quality)
        {
            bool Due(LaneWatchRecord r) => (_state.Now - r.EscortChanged).TotalHours >= EscortEveryHours;
            foreach (SupplyLane lane in lanes.Where(l => LaneAttrition.LevelOf(_state, l) == EscortLevel.Strong).OrderBy(l => l.Key, StringComparer.Ordinal))
                if (_attrition.SetEscortLevel(lane.Key, EscortLevel.Light, free: true) == null)
                    WatchOf(ai, lane.Key).EscortChanged = _state.Now;
            foreach (SupplyLane lane in lanes.Where(l => LaneAttrition.LevelOf(_state, l) == EscortLevel.Light).OrderBy(l => l.Key, StringComparer.Ordinal))
            {
                LaneWatchRecord record = WatchOf(ai, lane.Key);
                if (record.SecureSince != default && (_state.Now - record.SecureSince).TotalHours >= StandDownHours && Due(record)
                    && _attrition.SetEscortLevel(lane.Key, EscortLevel.None, free: true) == null)
                {
                    record.EscortChanged = _state.Now;
                    record.SecureSince = _state.Now;
                }
            }
            foreach (var cut in lanes.Where(l => WatchOf(ai, l.Key).CutSince is DateTime since && since != default && (_state.Now - since).TotalHours >= CutHours
                                                 && quality[l].Weakest != null)
                         .GroupBy(l => quality[l].Weakest).OrderBy(g => quality[g.First()].Quality).ThenBy(g => g.Key.Id, StringComparer.Ordinal).ToList())
            {
                foreach (SupplyLane lane in cut.OrderBy(l => l.Key, StringComparer.Ordinal).ToList())
                {
                    LaneWatchRecord record = WatchOf(ai, lane.Key);
                    if ((_state.Now - record.Rerouted).TotalDays < RerouteRespiteDays || (_state.Now - record.RerouteTried).TotalHours < EscortEveryHours)
                        continue;
                    record.RerouteTried = _state.Now;
                    if (Reroute(view, ai, lane, quality[lane].Quality))
                        record.Rerouted = _state.Now;
                }
                foreach (SupplyLane lane in cut.Where(l => WatchOf(ai, l.Key).Rerouted != _state.Now && LaneAttrition.LevelOf(_state, l) == EscortLevel.None && Due(WatchOf(ai, l.Key)))
                             .OrderBy(l => l.Key, StringComparer.Ordinal).ToList())
                    if (_attrition.SetEscortLevel(lane.Key, EscortLevel.Light, free: true) == null)
                        WatchOf(ai, lane.Key).EscortChanged = _state.Now;
            }
        }

        // A cut lane rerouted (see the class): of its side's other depots, the three nearest its base, the one whose way there (a sea route
        // no longer than RerouteLengthShare of the lane) is clearest as it knows it: the qualities of its own segments that way runs on
        // (within LaneNetwork.ShareNm), and its known threats on new water (a submarine Lanes.SubmarineThreat, a surface group
        // Lanes.SurfaceThreat, within the corridor, as the lanes weigh them), at CoverBelow at least and RerouteGain better than the lane
        // now. The base is then supplied from it (CampaignState.SupplySources, as the player's choice: Supply.SourceOf); the lanes are
        // drawn again at the next hour. True when rerouted.
        private bool Reroute(SideView view, SideAiState ai, SupplyLane lane, double now)
        {
            // ((Rework F3b, strict) A feeder is never rerouted: a port draws from its fleet base; a trunk is, to another depot.)
            if (lane.TopUp || lane.Feeder || !(_state.Base(lane.ToId) is BaseDefinition to) || !Sim.SupplyChain.ChoosesDepot(_state, to))
                return false;
            GeoPoint at = _state.Position(to);
            List<KnownEnemy> threats = view.Enemies.Where(e => (e.Kind == ContactKind.Submarine || e.Kind == ContactKind.Surface) && !KnownConvoy(e)
                                                               && (view.Now - e.Seen).TotalHours * Contact.MapFactor(e.Kind) <= RouteDanger.KnownHours).ToList();
            (BaseDefinition Depot, double Clear, double Nm)? best = null;
            foreach (BaseDefinition depot in _state.Definition.bases.Where(b => b.id != lane.FromId && b.id != to.id && _state.IsDepot(b) && _state.OwnerOf(b.id) == view.SideId)
                         .OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), at)).ThenBy(b => b.id, StringComparer.Ordinal).Take(3))
            {
                // (A few searches of the sea a round at most.)
                if (_rerouteSearches >= MaxRerouteSearches)
                    break;
                _rerouteSearches++;
                List<GeoPoint> route = _orders.Nav.FindPath(_state.Position(depot), at);
                if (route == null || route.Count < 2)
                    continue;
                double nm = NavGrid.LengthNm(route);
                if (nm > RerouteLengthShare * Math.Max(lane.LengthNm, MinLaneNm))
                    continue;
                double clear = 100;
                foreach (GeoPoint p in LaneNetwork.Samples(route, RerouteSampleNm))
                {
                    if (_seaLanes.Network.Nearest(view.SideId, p, LaneNetwork.ShareNm) is LaneSegment on)
                        clear = Math.Min(clear, _seaLanes.StateOf(on)?.Quality ?? 100);
                    else
                        clear = Math.Min(clear, 100 - threats.Where(e => GeoPoint.DistanceNm(e.Position, p) <= Sim.Lanes.CorridorNm)
                                                      .Sum(e => e.Kind == ContactKind.Submarine ? Sim.Lanes.SubmarineThreat : Sim.Lanes.SurfaceThreat));
                }
                if (clear >= CoverBelow && clear >= now + RerouteGain && (best == null || clear > best.Value.Clear || clear == best.Value.Clear && nm < best.Value.Nm))
                    best = (depot, clear, nm);
            }
            if (best == null)
                return false;
            BaseDefinition from = best.Value.Depot;
            _state.SupplySources[to.id] = from.id;
            _state.SupplySourceSides[to.id] = view.SideId;
            // ((F17) The player's rule: its first delivery from the new depot 48 h on. The lanes are drawn again at the next hour.)
            _flow?.SourceChanged(to, redraw: false);
            WatchOf(ai, from.id + ">" + to.id).Rerouted = _state.Now;
            _state.Tell(view.SideId, $"The {lane.Name} lane is cut: {to.name} is supplied from {from.name} now.", MessageKind.Supply, MessageLevel.Routine);
            return true;
        }

        // --- The enemy's trunks -------------------------------------------------------------------------------

        // The enemy's lane segments its submarines and raiders go for (see the class): each clear of his bases by LaneClearNm at its point
        // furthest from them, on a lane at least MinLaneNm long; a barrier across it there; the busiest trunks first (the most lanes
        // through), then the furthest from our naval bases (nuclear boats far, as before). Null without the lanes (the routes of old, Lanes).
        // (Kept by side until the network is drawn again or a base changes hands: the key.)
        // ((Audit L06) The key the network's Version and the holders' revision (OwnersStamp): no string joined on each call.)
        private readonly Dictionary<string, ((int Version, int Owners) Key, List<Lane> Trunks)> _trunks = new Dictionary<string, ((int, int), List<Lane>)>();
        private readonly OwnersStamp _trunkOwners = new OwnersStamp();

        internal List<Lane> EnemyTrunks(SideView view)
        {
            if (_seaLanes == null)
                return null;
            (int, int) key = (_seaLanes.Version, _trunkOwners.Of(_state));
            if (_trunks.TryGetValue(view.SideId, out var kept) && kept.Key == key)
                return kept.Trunks;
            List<Lane> made = MakeTrunks(view);
            _trunks[view.SideId] = (key, made);
            return made;
        }

        private List<Lane> MakeTrunks(SideView view)
        {
            var trunks = new List<Lane>();
            List<GeoPoint> ours = view.Bases.Where(b => b.kind == BaseKind.NavalBase).Select(b => _state.Position(b)).ToList();
            if (ours.Count == 0)
                return trunks;
            List<GeoPoint> his = _state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && owner != view.SideId).Select(b => _state.Position(b)).ToList();
            foreach (LaneSegment segment in _seaLanes.Network.Segments.Where(s => s.SideId != view.SideId && s.Points.Count >= 2 && s.Lanes.Any(l => l.LengthNm >= MinLaneNm)))
            {
                GeoPoint best = default;
                double clearest = LaneClearNm, bearing = 0;
                bool found = false;
                for (int i = 0; i < segment.Points.Count; i++)
                {
                    GeoPoint p = segment.Points[i];
                    // ((Audit L06) The nearest of his bases, given up as soon as one is nearer than the clearest point yet: this point is
                    // passed over then all the same.)
                    double clear = double.MaxValue;
                    for (int h = 0; h < his.Count && clear >= clearest; h++)
                        clear = Math.Min(clear, GeoPoint.DistanceNm(his[h], p));
                    if (clear < clearest)
                        continue;
                    clearest = clear;
                    best = p;
                    GeoPoint a = segment.Points[Math.Max(0, i - 1)], b = segment.Points[Math.Min(segment.Points.Count - 1, i + 1)];
                    bearing = GeoPoint.DistanceNm(a, b) > 0.01 ? GeoPoint.BearingDeg(a, b) : 0;
                    found = true;
                }
                if (!found)
                    continue;
                trunks.Add(new Lane
                {
                    // (Named as its first lane: "on the Yokosuka–Chinhae lane", LaneTask.Describe.)
                    Key = segment.Id, Name = segment.Lanes.OrderBy(l => l.Key, StringComparer.Ordinal).First().Name, Center = best, Barrier = Barrier(best, bearing, LaneBarrierNm), FromHomeNm = ours.Min(p => GeoPoint.DistanceNm(p, best)), Busy = segment.Lanes.Count,
                });
            }
            return trunks.OrderByDescending(t => t.Busy).ThenByDescending(t => t.FromHomeNm).ThenBy(t => t.Key, StringComparer.Ordinal).ToList();
        }

        // A light surface group raiding the enemy's busiest trunk in its reach (see the class): MaxLaneRaids at a time, a box across it for
        // LaneRaidHours once there; of the free groups of four ships or fewer (not patrol craft) within LightRaidNm that can sail there and
        // back, the nearest, one whose template lists "raid" preferred.
        private void RaidTrunks(SideView view, SideAiState ai)
        {
            // ((Rework P6, D4) An offensive's raiders on top: not among MaxLaneRaids.)
            if (ai.Tasks.OfType<LaneTask>().Count(l => l.Kind == LaneRaid && !l.Distraction) >= MaxLaneRaids || !(EnemyTrunks(view) is List<Lane> trunks))
                return;
            // ((Audit M10: the whole fleet weighed again, kinds and all, for every trunk) The groups that may raid at all, once: nothing below
            // changes them but a box given, which ends the pass. The cheapest tests first.)
            List<TaskForce> light = null;
            foreach (Lane trunk in trunks)
            {
                if (ai.Tasks.OfType<LaneTask>().Any(l => l.Lane == LaneRaid + ":" + trunk.Key || l.Kind == null && GeoPoint.DistanceNm(l.Center, trunk.Center) < LaneClearNm))
                    continue;
                light ??= Fleet(view).Where(t => t.Ships.Count <= 4 && Free(ai, t) && !Beaten(ai, t) && Sortie(t) && KindOf(t) != GroupKind.Patrol).ToList();
                if (light.Count == 0)
                    return;
                double Nm(TaskForce t) => GeoPoint.DistanceNm(t.Position, trunk.Center);
                TaskForce raider = Prefer(light.Where(t => Nm(t) <= LightRaidNm && !Spurned(ai, t, LaneRaid + ":" + trunk.Key) && CanReach(view, t, trunk.Center)
                                                           && Paced(ai, t, trunk.Center, lane: true)).OrderBy(Nm), RaidMissions, Nm);
                // ((Rework P3) Under its region's top: the game master's gate, the filter above; (R10) counted only once
                // its box is given.)
                if (raider == null)
                    continue;
                // ((Rework P3: task forces or subs raiding a supply line stay for a bit) The game master's raiders hold the trunk
                // Rhythm.RaiderStayHours once there; (R6) from its takeover on: Rhythm.RunsFor.)
                double hours = Rhythm.RunsFor(_state, view.SideId) ? Rhythm.RaiderStayHours : LaneRaidHours;
                if (AssignBox(ai, raider, LaneRaid, trunk.Key, trunk.Name, trunk.Center, GeoPoint.BearingDeg(raider.Position, trunk.Center), LaneBarrierNm / 2, hours) != null)
                {
                    Paced(ai, raider, trunk.Center, commit: true);
                    return;
                }
            }
        }
    }
}
