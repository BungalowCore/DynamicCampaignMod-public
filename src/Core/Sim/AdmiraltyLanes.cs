using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N4, section 8a: Admiralty Cover lane / Interdict on lane traffic; the convoy
    // run kept as a named convoy) The Admiralty and the supply lanes, from what the player's side knows (its own lanes' qualities and their
    // causes, weighed from its own contacts; the enemy's lanes, which both sides see):
    // - Cover lane (OrderKind.CoverLane): one of our lane segments under CoverBelow (50 %) with a submarine or surface group of the enemy
    //   known on it (its causes), offered with the intelligence orders' room and spacing (MaxIntelOrders, IntelEveryHours), only while we
    //   have a warship group or a patrol aircraft squadron to send: keep a group (or patrol aircraft) of ours on a Cover lane order on it
    //   (Missions.CoverLane, on station: Lanes.CoveredBy) for CoverLaneHours (12) in all within CoverLaneDays. One segment at a time, not one
    //   declined lately.
    // - Interdictions on the lanes (AdmiraltyOrder.OnLanes, an operation's "raid shipping to X"): progress in tonnes sunk on the enemy's
    //   lanes into the port: the abstract attacks of our groups on a segment of one of those lanes (OnLaneAttack, LaneAttrition.Attacked,
    //   its tonnes; on a trunk all of it, as the trunk carries the port's shipping too) and the lane traffic bound there we sink in battle
    //   (OnLaneTrafficSunk: LaneTraffic.Sank, its merchants' tonnes). Required: 1 % of his need (LaneRaidShare; 0.25 % since 1.0.3), what the
    //   order's "2 merchants" became: an attack sinks at most 0.5 % of his need (0.125 % since 1.0.3; less as his escorts rise), a battle's traffic 2-4 merchants
    //   at 2 % each (counted at a quarter of that since 1.0.3: RaidBattleShare). Also offered on its own, "Raid the lanes into X" (OfferLaneRaid), with the intelligence orders' room.
    // - The convoy run (AdmiraltyOperations.ConvoyRun): with no routine convoys left, the Admiralty plans a named convoy (Supply.Sail, its
    //   merchants from the pool: SupplyFleet.FormConvoy) for one of our bases behind a lane under CoverBelow or short of stock, from its
    //   depot with what the depot can spare of what the base lacks; it sails when the operation is accepted (SailRun), and its phases
    //   follow it as they followed a routine convoy.
    internal sealed partial class Admiralty
    {
        // (The Cover lane order's 12 h on station within 3 days kept.)
        public const double CoverBelow = AI.Commander.CoverBelow, CoverLaneDays = 3, CoverLaneHours = 12;
        // A lane raid (OfferLaneRaid): our group able to reach the enemy's lane into the port, within LaneRaidReachNm of it.
        public const double LaneRaidReachNm = BlockadeReachNm;

        // The lanes (set by CampaignSim once they are drawn) and their flow (the enemy's need, a merchant's tonnage). Null in a test's
        // Admiralty made alone: nothing of this.
        public Lanes Lanes;
        public LaneFlow Flow;

        // "the Yokosuka–Chinhae lane" (Missions.LaneName) for an order's segment.
        private string LaneNameOf(AdmiraltyOrder order) => Missions.LaneName(Lanes?.Network.Segment(order.SegmentId));

        // An enemy lane into the order's port with water within its corridor of `point`.
        private bool OnLaneInto(AdmiraltyOrder order, GeoPoint point) =>
            Lanes != null && Lanes.Network.Lanes.Any(l => l.SideId != order.SideId && l.ToId == order.BaseId
                                                          && l.Segments.Any(s => s.DistanceNm(point, Lanes.CorridorNm) <= Lanes.CorridorNm));

        // --- Interdictions on the lanes ------------------------------------------------------------------------

        // An abstract attack by one of our groups (see the class).
        public void OnLaneAttack(LaneAttack attack)
        {
            if (!(attack.Tonnes > 0) || attack.Attacker == null)
                return;
            // ((Rework G4) In Career his command's attacks only: Counts.)
            foreach (AdmiraltyOrder order in Active.Where(o => o.Kind == OrderKind.Interdict && o.OnLanes && Counts(o.SideId, attack.Attacker)
                                                              && attack.Segment.Lanes.Any(l => l.ToId == o.BaseId)))
                order.Progress += attack.Tonnes;
        }

        // The enemy's lane traffic sunk in a battle (see the class): `laneKey` "depot>base", its side, the tonnes.
        public void OnLaneTrafficSunk(string laneKey, string sideId, double tonnes, BattlePlan plan)
        {
            string to = laneKey?.Substring(laneKey.IndexOf('>') + 1);
            if (!(tonnes > 0) || to == null)
                return;
            // ((Rework G4) In Career a battle of his command's only: HisBattle.)
            foreach (AdmiraltyOrder order in Active.Where(o => o.Kind == OrderKind.Interdict && o.OnLanes && o.SideId != sideId && o.BaseId == to && (plan == null || HisBattle(o.SideId, plan))))
                order.Progress += tonnes * RaidBattleShare;
        }

        // ((1.0.3: scaled to a quarter) What a merchant sunk in a real battle counts toward a raid on the lanes: a
        // quarter of her tonnage (LaneFlow.MerchantTonnageOf, 2 % of his need), in step with the abstract attacks and LaneRaidShare cut to a
        // quarter (one such merchant had come to 8 times the order's ask). The pool still loses her whole tonnage (LaneFlow.SinkMerchants).
        public const double RaidBattleShare = 0.25;

        // What an interdiction on the lanes into a port of `enemySide`'s asks: LaneRaidShare of his need, to the hundred: 1 %
        // until 1.0.3; (lowered to 0.25 %) a quarter of it since the abstract attacks sink a quarter (LaneFlow.AttackShareOf),
        // so that the order takes about as long as before.
        public const double LaneRaidShare = 0.0025;

        private int LaneTonnesRequired(string enemySide) =>
            Math.Max(100, (int)(Math.Round(LaneRaidShare * (Flow?.NeedOf(enemySide) ?? 0) / 100) * 100));

        // Whether the enemy has a lane into `port` (shipping bound there to raid).
        private bool LaneInto(string sideId, BaseDefinition port) =>
            Lanes != null && Lanes.Network.Lanes.Any(l => l.SideId != sideId && l.ToId == port.id);

        // --- Cover lane ----------------------------------------------------------------------------------------

        // Hours a Cover lane order's segment is covered by a group or patrol aircraft of ours on station (Lanes.CoveredBy).
        private void CoverLanes(double hours)
        {
            if (hours <= 0 || Lanes == null)
                return;
            // ((Rework G4) In Career his command's: Counts.)
            foreach (AdmiraltyOrder order in Active.Where(o => o.Kind == OrderKind.CoverLane))
                if (Lanes.CoveredBy(order.SegmentId) is Mover m && Counts(order.SideId, m))
                    order.Progress += hours;
        }

        // A Cover lane offer (see the class), or none; with the intelligence orders' room (Update, after Watch).
        private void OfferCoverLane(string sideId)
        {
            if (Lanes == null || _state.Now < _state.NextAdmiraltyOrder
                || Standing.Count(o => o.SideId == sideId && !Urgent(o) && o.WarPlan == 0) >= MaxIntelOrders
                || !CareerRoom(Standing.Where(o => o.SideId == sideId))
                || Ours.Any(o => o.Kind == OrderKind.CoverLane && (Open(o.Status) || o.Status == OrderStatus.Pending)))
                return;
            // (Feasible: a warship group of ours, or a squadron of patrol aircraft.) ((Rework G4) In Career his command's.)
            bool able = _state.TaskForces.Any(t => Counts(sideId, t) && t.Ships.Count > 0 && Lanes.Warship(t))
                        || _state.Squadrons.Any(q => q.SideId == sideId && q.AirliftOf == null && (!InCareer || Career.CommandsSquadron(_state, q))
                                                     && q.Airframes.Any(a => Lanes.PatrolAircraft(_catalog, a.UnitIni)));
            if (!able)
                return;
            // ((Rework G4) In Career the worst segment his command can reach in time: Fits.)
            foreach (LaneSegment segment in Lanes.Network.SegmentsOf(sideId)
                         .Select(s => (Segment: s, Record: Lanes.StateOf(s)))
                         .Where(x => x.Record != null && x.Record.Quality < CoverBelow
                                     && (x.Record.SubmarineKnown || x.Record.SurfaceKnown)
                                     && Lanes.CoveredBy(x.Segment.Id) == null
                                     && !Ours.Any(o => o.Kind == OrderKind.CoverLane && o.SegmentId == x.Segment.Id
                                                       && (o.Status == OrderStatus.Declined || o.Status == OrderStatus.Lapsed) && (_state.Now - o.Offered).TotalHours < DeclinedMemoryHours))
                         .OrderBy(x => x.Record.Quality).ThenByDescending(x => x.Segment.Lanes.Count).ThenBy(x => x.Segment.Id, StringComparer.Ordinal)
                         .Select(x => x.Segment).ToList())
            {
                AdmiraltyOrder order = CoverLaneOrder(segment);
                order.SideId = sideId;
                if (!Fits(order))
                    continue;
                OfferOrder(order, sideId);
                _state.NextAdmiraltyOrder = _state.Now.AddHours(IntelEveryHours);
                return;
            }
        }

        // A Cover lane order for `segment` (OfferCoverLane).
        private AdmiraltyOrder CoverLaneOrder(LaneSegment segment)
        {
            LaneSegmentState record = Lanes.StateOf(segment);
            string name = Missions.LaneName(segment);
            string threat = record.SubmarineKnown ? "a submarine contact" : "an enemy surface group";
            return new AdmiraltyOrder
            {
                Kind = OrderKind.CoverLane,
                Title = $"Cover {name}",
                // (The mission named as the MISSION panel names it, and what does not count.)
                Briefing = $"Our sensors hold {threat} on {name}, {_battles.Where(segment.Mid)}: the lane is down to {record.Quality:0} %. Give a warship group or patrol "
                           + $"aircraft the mission Cover a lane (Escort and cover) on that stretch and keep it on station for {CoverLaneHours:0} hours in all within "
                           + $"{CoverLaneDays:0} days. Sailing into the circle without that mission does not count.",
                DurationHours = CoverLaneDays * 24,
                SegmentId = segment.Id,
                Area = segment.Mid,
                AreaNm = Lanes.CorridorNm,
                Required = (int)CoverLaneHours,
                RewardPoints = 40,
                RewardRenown = 30,
                PenaltyRenown = 10,
                IntelSource = "our sensors",
                IntelReport = $"{threat} on {name}",
            };
        }

        // (A group could sail into the order's circle with nothing counted, and the player could not tell which row of
        // the Cover a lane list the order meant. What counts, said on the briefing (EXECUTION), the progress and the failure; the stretch the
        // order names first in the list, marked (CoverLaneChoices, Missions.CoverLaneRow), and named on the lane's tooltip (CoverOrderOn).

        // The briefing's EXECUTION line for a Cover lane order (OrderBriefing), in place of the area's.
        public string CoverLaneCounts(AdmiraltyOrder order) =>
            $"Counts: only the hours a warship group or patrol aircraft of yours is on the mission Cover a lane on this stretch of {LaneNameOf(order)}, within "
            + $"{Lanes.CorridorNm:0} nm of it. The circle on the map marks the stretch; being in it on another mission counts nothing.";

        // Who covers the order's stretch now, for its progress: the unit on station there (Lanes.CoveredBy; in Career, his command's: Counts),
        // or "none".
        private string CoveringNow(AdmiraltyOrder order) => Lanes?.CoveredBy(order.SegmentId) is Mover m && Counts(order.SideId, m) ? m.Name : "none";

        // The side's Cover lane order under way on this stretch, or null (the list's ORDERED row, the lane's tooltip line).
        public AdmiraltyOrder CoverOrderOn(string sideId, string segmentId)
        {
            if (segmentId == null)
                return null;
            foreach (AdmiraltyOrder o in _state.AdmiraltyOrders)
                if (o.Status == OrderStatus.Active && o.Kind == OrderKind.CoverLane && o.SideId == sideId && o.SegmentId == segmentId)
                    return o;
            return null;
        }

        // The MISSION panel's Cover a lane list for a unit of `sideId` at `from`: the stretch an order under way names first, from however far
        // down the list it lies (as Strike base's ordered base: OrderedFirst), then the nearest, `most` in all. With no such order, the nearest
        // as before.
        public List<LaneSegment> CoverLaneChoices(string sideId, GeoPoint from, int most)
        {
            if (Lanes == null)
                return new List<LaneSegment>();
            List<LaneSegment> nearest = Lanes.Network.SegmentsOf(sideId).OrderBy(s => s.DistanceNm(from)).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
            return OrderedFirst(nearest.Where(s => CoverOrderOn(sideId, s.Id) != null), nearest, most);
        }

        // --- Raids on the enemy's lanes -------------------------------------------------------------------------

        // ((1.0: a raid on the supply lanes was offered about 90 % of the time; now a wait of 48 h after a raid ends, and for the
        // same port 48 h, and a decline holds back all raids) A raid on the lanes on its own is the one offer that can be made almost always, so
        // it took nearly every slot that opened, and the same port came straight back. Now no raid of a side's on its own is offered while one is
        // open, nor until LaneRaidWaitHours after the last one ended, however it ended (done, failed, withdrawn, declined, lapsed: End), or was
        // offered (OfferOrder): CampaignState.LaneRaidNext, an older save's none. One open at a time and the wait after each, the port of the last
        // can't come back within the wait either, and a raid declined in Theatre Commander holds back all of them. Meanwhile the slot stays open
        // for the other orders. Every post, Career and Theatre Commander; on the watch only (nothing per frame).
        public const double LaneRaidWaitHours = 48;

        // A raid on the enemy's lanes on its own: "Raid the lanes into X" (OfferLaneRaid, the war plan's support, a Career start's first order).
        // Not a phase of an operation (the board's or an allied fleet's given to him, HeldOperationId), nor a raid on one convoy (TargetId).
        internal static bool LaneRaidAlone(AdmiraltyOrder o) =>
            o.Kind == OrderKind.Interdict && o.OnLanes && o.OperationId == 0 && o.HeldOperationId == 0 && o.TargetId == 0;

        // No raid of the side's on its own to offer now: one is open, or the wait after the last isn't over.
        private bool LaneRaidWaits(string sideId) =>
            (_state.LaneRaidNext.TryGetValue(sideId, out DateTime next) && _state.Now < next)
            || Ours.Any(o => o.SideId == sideId && LaneRaidAlone(o) && Open(o.Status));

        // The wait pushed on as a raid on its own is offered or ends (never brought forward).
        private void LaneRaidWait(AdmiraltyOrder order)
        {
            if (order.SideId == null || !LaneRaidAlone(order))
                return;
            DateTime next = _state.Now.AddHours(LaneRaidWaitHours);
            if (!_state.LaneRaidNext.TryGetValue(order.SideId, out DateTime was) || was < next)
                _state.LaneRaidNext[order.SideId] = next;
        }

        // (A standalone "raid the lanes into X" among the intelligence orders) A raid on the enemy's lanes into one of his ports (an Interdict
        // OnLanes, as the sea control's phase), with the intelligence orders' room and spacing as OfferCoverLane: offered only while a
        // submarine or surface warship group of ours can reach one of those lanes (at sea or in port, needing no port, its fuel enough
        // there and back, within LaneRaidReachNm), the port whose lane comes nearest to such a group (his lanes both sides see; our own
        // groups: fog-fair); not a depot (no lane runs into it), nor a port ordered already or turned down lately. ((1.0) Only
        // what Fits: in Career inside his area.) ((1.0) Not while one is open, nor within LaneRaidWaitHours of the last: LaneRaidWaits.)
        private void OfferLaneRaid(string sideId)
        {
            if (Lanes == null || Flow == null || _state.Now < _state.NextAdmiraltyOrder
                || Standing.Count(o => o.SideId == sideId && !Urgent(o) && o.WarPlan == 0) >= MaxIntelOrders
                || !CareerRoom(Standing.Where(o => o.SideId == sideId)) || LaneRaidWaits(sideId))
                return;
            // ((Rework G4) In Career his command's groups: Counts.)
            List<TaskForce> able = _state.TaskForces.Where(t => Counts(sideId, t) && t.Convoy == null && t.Ships.Count > 0
                                                                && (t.Ships.All(s => _catalog.IsSubmarine(s.UnitIni)) || Lanes.Warship(t))
                                                                && AI.AiTask.NeedsPort(_state, _catalog, t) == null).ToList();
            if (able.Count == 0)
                return;
            // (Its fuel there and back: each ship's above the reserve times its endurance, the shortest-legged deciding; nuclear: no limit.)
            // ((1.0.1, package 3, S5) At the step it sails: a group at Full burns more a mile, Logistics.BurnFactor.)
            double Reach(TaskForce t) => t.Ships.Select(s => _catalog.Ship(s.UnitIni)).Zip(t.Ships, (spec, s) => spec.Nuclear || spec.EnduranceNm <= 0
                                             ? double.PositiveInfinity : (s.Fuel - AI.AiTask.PortFuel) * spec.EnduranceNm / 2 / Logistics.BurnFactor(t)).DefaultIfEmpty(0).Min();
            // ((Audit L07) A segment beyond LaneRaidReachNm of a group by its middle not measured point by point, a group's reach worked out
            // once.)
            // ((1.0: a raid on the supply lanes was offered about 90 % of the time) The pairs in reach, nearest first (then by lane
            // key, then segment id, the first group among equals, as the loops took them), the first that Fits offered: in Career only inside
            // his area, as every other order (InHisArea). The nearest went out with no Fits, so the raid got
            // through where everything else was held to his area. None that fits: no raid.)
            var pairs = new List<(SupplyLane Lane, LaneSegment Segment, TaskForce Group, double Nm)>();
            var reach = new double?[able.Count];
            foreach (SupplyLane l in Lanes.Network.Lanes)
            {
                if (l.SideId == sideId || !(_state.Base(l.ToId) is BaseDefinition b) || _state.IsDepot(b) || _state.OwnerOf(b.id) != l.SideId
                    || Ordered(0, b.id) || RecentlyRefused(OrderKind.Interdict, 0, b.id))
                    continue;
                foreach (LaneSegment s in l.Segments)
                    for (int g = 0; g < able.Count; g++)
                    {
                        double nm = s.DistanceNm(able[g].Position, LaneRaidReachNm);
                        if (nm > LaneRaidReachNm || nm > (reach[g] ??= Reach(able[g])))
                            continue;
                        pairs.Add((l, s, able[g], nm));
                    }
            }
            foreach (var pair in pairs.OrderBy(p => p.Nm).ThenBy(p => p.Lane.Key, StringComparer.Ordinal).ThenBy(p => p.Segment.Id, StringComparer.Ordinal))
            {
                BaseDefinition port = _state.Base(pair.Lane.ToId);
                int tonnes = LaneTonnesRequired(pair.Lane.SideId);
                GeoPoint at = pair.Segment.NearestPoint(pair.Group.Position);
                var order = new AdmiraltyOrder
                {
                    SideId = sideId,
                    Kind = OrderKind.Interdict,
                    OnLanes = true,
                    DurationHours = InterdictDays * 24,
                    BaseId = port.id,
                    Area = at,
                    AreaNm = Lanes.CorridorNm,
                    Required = tonnes,
                    RewardPoints = 50,
                    RewardRenown = 40,
                    PenaltyRenown = 15,
                };
                if (!Fits(order))
                    continue;
                order.Title = $"Raid the lanes into {port.name}";
                order.Briefing = $"{port.name} lives on the enemy's supply lanes into it; the nearest runs {_battles.Where(at)}. Sink about {Lanes.AboutTonnes(tonnes)} of the shipping on "
                                 + $"those lanes within {InterdictDays:0} days: submarines or surface groups on them attack their traffic, and the traffic met in battle there counts too.";
                OfferOrder(order, sideId);
                _state.NextAdmiraltyOrder = _state.Now.AddHours(IntelEveryHours);
                return;
            }
        }

        // --- The convoy run ------------------------------------------------------------------------------------

        // The base a convoy run would bring through (see the class), its depot and the cargo, or null: of our bases (not depots) with a lane
        // of ConvoyRunHours or more at the convoys' speed, whose lane is under CoverBelow or which is short (Supply.Shortfall), the one
        // whose lane is weakest; the cargo what it lacks, as far as its depot can spare it (beyond its own target), none: not that one; and
        // only while the side has the tonnage for a convoy's merchants.
        private (BaseDefinition To, BaseDefinition Depot, BaseStock Cargo)? RunPlan(string sideId)
        {
            if (Lanes == null || Flow == null || Flow.TonnageOf(sideId) < Supply.MerchantsPerConvoy * Flow.MerchantTonnageOf(sideId))
                return null;
            foreach (SupplyLane lane in Lanes.Network.LanesOf(sideId).Where(l => !l.TopUp && l.LengthNm / LaneFlow.MapKnots >= ConvoyRunHours)
                         .OrderBy(l => Lanes.QualityOf(l).Quality).ThenBy(l => l.Key, StringComparer.Ordinal))
            {
                BaseDefinition to = _state.Base(lane.ToId), depot = _state.Base(lane.FromId);
                if (to == null || depot == null || _state.IsDepot(to) || Ordered(0, to.id) || RecentlyRefused(OrderKind.CoverConvoy, 0, to.id))
                    continue;
                BaseStock lack = _supply.Shortfall(to);
                if (Lanes.QualityOf(lane).Quality >= CoverBelow && lack.IsEmpty)
                    continue;
                if (lack.IsEmpty)
                    lack = _supply.Shortfall(to, always: true);
                BaseStock cargo = RunCargo(to, depot, lack);
                if (!cargo.IsEmpty)
                    return (to, depot, cargo);
            }
            return null;
        }

        // What a run brings `to`: what it lacks, as far as its depot can spare it (beyond its own target).
        private BaseStock RunCargo(BaseDefinition to, BaseDefinition depot, BaseStock lack)
        {
            BaseStock stock = _state.StockOf(depot.id), own = _state.TargetOf(depot.id);
            var cargo = new BaseStock { BaseId = to.id };
            foreach (var entry in lack.Ammo.Where(e => e.Value > 0))
                cargo.Add(entry.Key, Math.Min(entry.Value, Math.Max(0, stock.AmmoOf(entry.Key) - own.AmmoOf(entry.Key))));
            cargo.ShipFuelT = Math.Min(lack.ShipFuelT, Math.Max(0, stock.ShipFuelT - own.ShipFuelT));
            cargo.JetFuelT = Math.Min(lack.JetFuelT, Math.Max(0, stock.JetFuelT - own.JetFuelT));
            return cargo;
        }

        // The point `share` of the way along a route.
        private static GeoPoint Along(List<GeoPoint> route, double share)
        {
            double left = NavGrid.LengthNm(route) * share;
            for (int i = 1; i < route.Count; i++)
            {
                double leg = GeoPoint.DistanceNm(route[i - 1], route[i]);
                if (leg >= left)
                    return GeoPoint.Offset(route[i - 1], GeoPoint.BearingDeg(route[i - 1], route[i]), left);
                left -= leg;
            }
            return route[route.Count - 1];
        }

        // A convoy run accepted: its named convoy formed and sailed from the depot with the cargo (taken from the depot's stock), its phases
        // aimed at it (the route to clear, the convoy to see in). False when it can't sail (nothing left to carry, no sea route, its base
        // lost meanwhile): the operation is called off, nobody's fault. A run whose phases already have their convoy (one at sea when
        // offered, an older save's) sails nothing.
        private bool SailRun(AdmiraltyOperation operation)
        {
            List<AdmiraltyOrder> phases = PhasesOf(operation).ToList();
            AdmiraltyOrder cover = phases.FirstOrDefault(p => p.Kind == OrderKind.CoverConvoy);
            if (cover == null || cover.TargetId != 0)
                return true;
            BaseDefinition to = _state.Base(cover.BaseId);
            if (to == null || _state.OwnerOf(to.id) != operation.SideId || !(Supply.SourceOf(_state, to) is BaseDefinition depot))
                return false;
            BaseStock cargo = RunCargo(to, depot, _supply.Shortfall(to, always: true));
            if (cargo.IsEmpty)
                return false;
            _state.StockOf(depot.id).Add(cargo, -1);
            TaskForce convoy = _supply.Sail(operation.SideId, depot, to, cargo);
            if (convoy == null)
                return false;
            int merchants = convoy.Convoy.Merchants(convoy).Count();
            int required = (int)Math.Ceiling(merchants * 2 / 3.0);
            string name = convoy.Name.Split(':')[0];
            foreach (AdmiraltyOrder phase in phases.Where(p => p.Kind == OrderKind.ClearRoute || p.Kind == OrderKind.CoverConvoy))
            {
                phase.TargetId = convoy.Id;
                phase.Title = phase.Title.Replace("the run's convoy", name);
                phase.Briefing = phase.Briefing.Replace("the run's convoy", name);
                if (phase.Kind == OrderKind.CoverConvoy)
                {
                    phase.TargetShips = merchants;
                    phase.Required = required;
                    phase.Area = convoy.Position;
                }
                else
                    phase.Area = AheadOf(convoy, 0.4);
            }
            _state.Tell(operation.SideId, $"{name} sails from {depot.name} for {to.name}: {Supply.Describe(cargo)}.", MessageKind.Admiralty, MessageLevel.Routine, convoy.Position, convoy.Id);
            return true;
        }
    }
}
