using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.Sim
{
    // (Rework N3: traffic joins battles) A lane's traffic in the battles that happen anyway:
    // - When a battle's point (Engagement.Point) lies within the corridor (Lanes.CorridorNm, 50 nm) of a side's lanes, a merchant group of
    //   that side may join it (Battles.Plan, through Battles.Traffic): one a side at most, with a chance of LeastChance (25 %) up to
    //   MostChance (50 %) for the busiest water: the share of the side's merchant tonnage its lanes there carry (LaneFlow's shares of the
    //   pool), the most from BusyShare (a quarter of it) up. The lane it comes from is drawn by those shares (evenly with none). It is
    //   LeastMerchants-MostMerchants (2-4) of the lane's depot's merchants, escorted as the lane's level pays for (LaneAttrition: None no
    //   escort, Light 1, Strong 2 of the depot's escort class, Supply.EscortFor; none if its nation has no class). Drawn once an engagement,
    //   seeded by the game, the engagement and the side: the contact screen plans its battle at each click, the same group each time.
    // - It is a real group in the battle, played or auto-resolved: a TaskForce with a Convoy (Convoy.LaneKey set), so the battle's convoy
    //   rules apply to it (BattleOrders: an AI one breaks away along its lane, its first escort keeps station and fights), placed on its lane
    //   nearest the battle's point, ApartNm (10 nm) at least off the other side's ships where it can, heading on along it. It is no campaign
    //   unit: never in CampaignState.TaskForces (nothing on the map, no contact, no move), so the battle's bookkeeping, which looks a group
    //   up in the state, leaves it be.
    // - After the battle (Battles.Fought): the merchants it lost come off the pool at the merchant share each (LaneFlow.SinkMerchants, 2 % of
    //   the need: real ships, as a named convoy's) and count on the lane where it sailed for 7 days, SinkingThreat each (Lanes.RecordSinking);
    //   its side is told. Its escorts lost are warships lost, as any
    //   (WarWill); its merchants cost no war will (only a named convoy's do: WarWill.Losses). The survivors go back into the abstract flow:
    //   the group is simply forgotten. (The pool only, not the result) Its merchants count nothing in the battle's result
    //   (Scoring.LaneTrafficMerchant: no value, points, renown nor victory; Battles.Rewards: no ConvoysStruck, no AI ConvoyLosses), nor do
    //   they end their side's fight in the auto-resolve (WeaponExchange.BreakOff); its escorts count as any warship.
    internal sealed class LaneTraffic
    {
        public const double LeastChance = 0.25, MostChance = 0.5, BusyShare = 0.25, ApartNm = 10, AheadNm = 30;
        public const int LeastMerchants = 2, MostMerchants = 4;
        // ((1.0.1, game master takeover, package 6, row 52: kept, at reduced chances, a quarter: 6-12 %) The traffic of a side
        // the game master owns (AI.Rhythm.OwnsSide) joins at a quarter of the chance (6.25 to 12.5 %); the player's side's as before.
        public const double EnemyTrafficShare = 0.25;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly NavGrid _nav;
        private readonly Supply _supply;
        private readonly Lanes _lanes;
        private readonly LaneFlow _flow;

        // The traffic drawn for the engagement being planned (its id; its groups, none: drawn and none came). Only the last: a new
        // engagement draws again.
        private int _engagementId = int.MinValue;
        private readonly List<TrafficGroup> _drawn = new List<TrafficGroup>();

        public LaneTraffic(CampaignState state, IUnitCatalog catalog, NavGrid nav, Supply supply, Lanes lanes, LaneFlow flow)
        {
            _state = state;
            _catalog = catalog;
            _nav = nav;
            _supply = supply;
            _lanes = lanes;
            _flow = flow;
        }

        private string GameSeed => LaneFlow.GameSeedOf(_state);

        // A side's lanes with water within the corridor of `point`. ((Audit) Both ends still held
        // by the side (LaneFlow.Work leaves the others out too): a capture inside a step redraws the lanes only as the step ends (Lanes.Deferring, audit H03), so a
        // lane into a port lost earlier in that step is still in the network meanwhile.)
        public List<SupplyLane> LanesNear(string sideId, GeoPoint point) =>
            _lanes.Network.LanesOf(sideId).Where(l => _state.OwnerOf(l.FromId) == sideId && _state.OwnerOf(l.ToId) == sideId
                                                      && l.Segments.Any(s => s.DistanceNm(point, Lanes.CorridorNm) <= Lanes.CorridorNm)).ToList();

        // A lane's share of its side's merchant tonnage (LaneFlow: its share of the pool over all of the side's).
        private double ShareOf(SupplyLane lane, SideFlow flow)
        {
            double total = flow.Rows.Sum(r => r.ShareT);
            return total > 0 ? (flow.Rows.FirstOrDefault(r => r.Lane.Key == lane.Key)?.ShareT ?? 0) / total : 0;
        }

        // The chance a merchant group of a side joins a battle at `point` (see the class): 0 with no lane of its there or no tonnage.
        public double ChanceOf(string sideId, GeoPoint point)
        {
            List<SupplyLane> near = LanesNear(sideId, point);
            if (near.Count == 0 || !(_flow.TonnageOf(sideId) > 0))
                return 0;
            SideFlow flow = _flow.FlowOf(sideId);
            double busy = near.Sum(l => ShareOf(l, flow));
            double chance = LeastChance + (MostChance - LeastChance) * Math.Min(1, busy / BusyShare);
            return !_state.IsPlayerSide(sideId) && AI.Rhythm.OwnsSide(_state, sideId) ? chance * EnemyTrafficShare : chance;
        }

        // (Battles.Plan) The lanes' traffic in a battle and where each group starts: drawn once an engagement (see the class), placed
        // against the units already in its plan (`placed`).
        public List<(TaskForce Group, Placement Placement)> For(Engagement engagement, IReadOnlyList<BattleUnit> placed)
        {
            if (engagement == null)
                return new List<(TaskForce, Placement)>();
            if (engagement.Id != _engagementId)
            {
                _engagementId = engagement.Id;
                _drawn.Clear();
                foreach (string sideId in new[] { engagement.PlayerSideId, engagement.EnemySideId }.Where(s => s != null).Distinct())
                    if (Draw(engagement, sideId) is TrafficGroup group)
                        _drawn.Add(group);
            }
            return _drawn.Select(g => (g.Group, Place(g, placed))).ToList();
        }

        // A side's group for the engagement, or none.
        // ((1.0.4 contact rings, S4: "Lane escorts and merchants appear in a contact only when the lane is what the fight is about: one side is
        // there to attack or to cover that lane. This replaces the chance that hung on the enemy's income.") A contact opened at a ring
        // (Engagement.Ringed): a side's traffic comes from its lanes near the battle that a group in the contact is there for (About), always,
        // none from any other; drawn by their shares among those, as before. A landing is ringed (Battles.RingLanding) and takes this rule like
        // any ringed contact. Any other contact (a SEAL insertion, the surprise submarine, a stand-off raid, an older save's): the chance, as before.
        private TrafficGroup Draw(Engagement engagement, string sideId)
        {
            var rng = new Random(LaneFlow.Seed(GameSeed + "/traffic/" + engagement.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + sideId));
            List<SupplyLane> near;
            if (engagement.Ringed)
            {
                near = LanesNear(sideId, engagement.Point).Where(l => About(engagement, l)).OrderBy(l => l.Key, StringComparer.Ordinal).ToList();
                if (near.Count == 0 || !(_flow.TonnageOf(sideId) > 0))
                    return null;
            }
            else
            {
                double chance = ChanceOf(sideId, engagement.Point);
                if (!(rng.NextDouble() < chance))
                    return null;
                near = LanesNear(sideId, engagement.Point).OrderBy(l => l.Key, StringComparer.Ordinal).ToList();
            }
            SideFlow flow = _flow.FlowOf(sideId);
            double[] weights = near.Select(l => ShareOf(l, flow)).ToArray();
            double sum = weights.Sum(), pick = rng.NextDouble() * (sum > 0 ? sum : near.Count);
            SupplyLane lane = near[near.Count - 1];
            for (int i = 0; i < near.Count; i++)
            {
                pick -= sum > 0 ? weights[i] : 1;
                if (pick < 0)
                {
                    lane = near[i];
                    break;
                }
            }
            return Make(lane, engagement.Point, rng);
        }

        // ((1.0.4 contact rings, S4) Whether `lane` is what the contact is about: a group or flight in it is there to cover the lane (a Cover lane
        // mission on one of its segments, the player's or the AI's, or an AI CoverLaneTask there) or, of the other side, to attack it (an AI lane
        // box, LaneTask, on that lane: its key, or its middle within the lane's corridor).
        // OPEN: the player has no order to attack an enemy lane; a group of his on Patrol or Hunt whose area's centre lies within the lane's
        // corridor counts as there to attack it.
        internal bool About(Engagement engagement, SupplyLane lane)
        {
            foreach (Mover m in engagement.Contacts)
            {
                bool own = m.SideId == lane.SideId;
                GroupMission mission = m.Mission;
                if (own && mission?.Kind == MissionKind.CoverLane && OnLane(lane, mission.SegmentId))
                    return true;
                if (!own && mission != null && (mission.Kind == MissionKind.Patrol || mission.Kind == MissionKind.Hunt) && InCorridor(lane, mission.Point))
                    return true;
                AI.AiTask task = _state.AiSides.TryGetValue(m.SideId, out AI.SideAiState ai) ? ai.TaskOf(m.Id) : _state.IsPlayerSide(m.SideId) ? _state.Command?.Memory?.TaskOf(m.Id) : null;
                if (own && task is AI.CoverLaneTask cover && OnLane(lane, cover.SegmentId))
                    return true;
                if (!own && task is AI.LaneTask box && !IsBoxKind(box.Kind) && (box.Lane == lane.Key || InCorridor(lane, box.Center)))
                    return true;
            }
            return false;
        }

        // The kinds of LaneTask box that are no lane's (a blockade, a port's approaches, a hunt, a scouting sweep, a coastal patrol, a sortie,
        // a demonstration).
        private static bool IsBoxKind(string kind) =>
            kind == AI.LaneTask.Blockade || kind == AI.LaneTask.SubBlockade || kind == AI.LaneTask.Approach || kind == AI.LaneTask.Hunt || kind == AI.LaneTask.Scout
            || kind == AI.LaneTask.Coastal || kind == AI.LaneTask.Sortie || kind == AI.LaneTask.Demonstration;

        private static bool OnLane(SupplyLane lane, string segmentId)
        {
            if (segmentId == null)
                return false;
            foreach (LaneSegment s in lane.Segments)
                if (s.Id == segmentId)
                    return true;
            return false;
        }

        private static bool InCorridor(SupplyLane lane, GeoPoint point)
        {
            foreach (LaneSegment s in lane.Segments)
                if (s.DistanceNm(point, Lanes.CorridorNm) <= Lanes.CorridorNm)
                    return true;
            return false;
        }

        // The group (see the class): its merchants, then its escorts, in convoy order (two columns, the first escort ahead, the second astern).
        private TrafficGroup Make(SupplyLane lane, GeoPoint point, Random rng)
        {
            string nation = _state.NationOf(lane.SideId, _state.Base(lane.FromId)?.nation);
            var (merchants, flag) = _supply.MerchantsFor(lane.SideId, nation);
            int count = rng.Next(LeastMerchants, MostMerchants + 1);
            EscortLevel level = LaneAttrition.LevelOf(_state, lane);
            string escort = level == EscortLevel.None ? null : _supply.EscortFor(lane.SideId, nation);
            int escorts = escort == null ? 0 : level == EscortLevel.Strong ? 2 : 1;
            var group = new TaskForce
            {
                Id = _state.NextId(), Name = $"Lane traffic ({lane.Name})", SideId = lane.SideId, Nation = nation, SpeedKnots = Supply.ConvoyKnots,
                Convoy = new Convoy { FromBaseId = lane.FromId, ToBaseId = lane.ToId, Ships = count, Phase = ConvoyPhase.Outbound, LaneKey = lane.Key },
            };
            for (int i = 0; i < count; i++)
            {
                string unit = merchants.Count > 0 ? merchants[rng.Next(merchants.Count)] : "civ_ms_freighter_a";
                group.Ships.Add(new Hull { Id = _state.NextShipId(), UnitIni = unit, Variant = _supply.FlagVariant(unit, flag, rng), Name = $"{_catalog.DisplayName(unit)} (lane traffic)", Fuel = 1 });
            }
            var escortIds = new HashSet<int>();
            for (int i = 0; i < escorts; i++)
            {
                // (Under its nation's flag, as the merchants under theirs: Supply.FlagVariant, none of that flag: any.)
                var hull = new Hull { Id = _state.NextShipId(), UnitIni = escort, Variant = _supply.FlagVariant(escort, nation, rng), Name = $"{_catalog.DisplayName(escort)} (lane escort)" };
                Logistics.Fill(hull, _catalog.Ship(escort));
                group.Ships.Add(hull);
                escortIds.Add(hull.Id);
                if (i == 0)
                    group.Convoy.EscortId = hull.Id;
            }
            for (int i = 1; i < count; i++)
                group.Stations[group.Ships[i].Id] = new Station { Right = Supply.ColumnNm * (i % 2), Ahead = -Supply.ColumnNm * (i / 2) };
            for (int i = 0; i < escorts; i++)
                group.Stations[group.Ships[count + i].Id] = new Station { Right = Supply.ColumnNm / 2, Ahead = i == 0 ? Supply.EscortAheadNm : -Supply.ColumnNm * ((count - 1) / 2) - Supply.EscortAheadNm };
            List<GeoPoint> samples = LaneNetwork.Samples(lane.Route, LaneNetwork.SampleNm);
            int nearest = Enumerable.Range(0, samples.Count).OrderBy(i => GeoPoint.DistanceNm(samples[i], point)).First();
            group.Position = samples[nearest];
            return new TrafficGroup { Group = group, Samples = samples, At = samples[nearest], Escorts = escortIds };
        }

        // Where it starts in this plan: its lane's point nearest the battle's, ApartNm off the other side's ships at least (the nearest such
        // within the corridor, else the nearest), heading AheadNm on along the lane; its campaign course the rest of the lane (an AI group's
        // way out of the battle, BattleOrders).
        private Placement Place(TrafficGroup traffic, IReadOnlyList<BattleUnit> placed)
        {
            List<GeoPoint> enemies = placed.Where(u => u.SideId != traffic.Group.SideId && (u.Kind == BattleUnitKind.Ship || u.Kind == BattleUnitKind.Submarine))
                .Select(u => u.Position).ToList();
            List<int> order = Enumerable.Range(0, traffic.Samples.Count).Where(i => GeoPoint.DistanceNm(traffic.Samples[i], traffic.At) <= Lanes.CorridorNm)
                .OrderBy(i => GeoPoint.DistanceNm(traffic.Samples[i], traffic.At)).ToList();
            List<int> clear = order.Where(i => enemies.All(e => GeoPoint.DistanceNm(e, traffic.Samples[i]) >= ApartNm) && _nav.IsNavigable(traffic.Samples[i])).Take(1).ToList();
            int start = clear.Count > 0 ? clear[0] : order.Count > 0 ? order[0] : 0;
            int ahead = Math.Min(traffic.Samples.Count - 1, start + (int)Math.Round(AheadNm / LaneNetwork.SampleNm));
            TaskForce group = traffic.Group;
            group.Position = traffic.Samples[start];
            group.Route.Clear();
            for (int i = ahead; i < traffic.Samples.Count; i += 10)
                group.Route.Add(new RoutePoint { Point = traffic.Samples[i] });
            if (ahead < traffic.Samples.Count - 1)
                group.Route.Add(new RoutePoint { Point = traffic.Samples[traffic.Samples.Count - 1] });
            return new Placement { Position = group.Position, Waypoint = ahead != start ? traffic.Samples[ahead] : (GeoPoint?)null };
        }

        // (Rework N4) A lane's traffic sunk in a battle: the lane's key, its side, the tonnes, the battle (the Admiralty's interdictions:
        // Admiralty.OnLaneTrafficSunk).
        public event Action<string, string, double, BattlePlan> Sank;

        // (Battles.Fought) A battle's traffic lost: its merchants off the pool and on the lane (see the class), its side told.
        public void AfterBattle(BattlePlan plan, ICollection<string> destroyed)
        {
            foreach (IGrouping<TaskForce, BattleUnit> units in plan.Units.Where(u => u.TaskForce?.Convoy?.LaneKey != null).GroupBy(u => u.TaskForce).ToList())
            {
                TaskForce group = units.Key;
                TrafficGroup traffic = _drawn.FirstOrDefault(d => d.Group == group);
                bool Escort(BattleUnit u) => traffic != null ? traffic.Escorts.Contains(u.Hull?.Id ?? 0) : _catalog.Ship(u.UnitIni)?.Merchant != true;
                int merchants = units.Count(u => destroyed.Contains(u.Tag) && !Escort(u)), escorts = units.Count(u => destroyed.Contains(u.Tag) && Escort(u));
                string name = _lanes.Network.Lane(group.Convoy.LaneKey)?.Name ?? group.Convoy.LaneKey;
                string place = CampaignLogs.Place(_state, plan.Engagement.Point);
                if (merchants > 0)
                {
                    // (Real ships in a battle: their tonnage at the merchant share, LaneFlow.MerchantShare, as a named convoy's.)
                    double tonnes = merchants * _flow.MerchantTonnageOf(group.SideId);
                    _flow.SinkMerchants(group.SideId, merchants);
                    _lanes.RecordSinking(group.SideId, traffic?.At ?? group.Position, _state.Now, merchants, tonnes);
                    Sank?.Invoke(group.Convoy.LaneKey, group.SideId, tonnes, plan);
                }
                _state.Tell(group.SideId, merchants + escorts == 0 ? $"Our traffic on the {name} lane came through the battle {place} with no loss."
                                          : $"Our traffic on the {name} lane was caught in the battle {place}: {merchants} merchant{(merchants == 1 ? "" : "s")} lost"
                                            + (escorts > 0 ? $", and {escorts} of its escorts" : "") + ".",
                    MessageKind.Supply, merchants + escorts == 0 ? MessageLevel.Routine : MessageLevel.Notice, plan.Engagement.Point);
            }
            if (_engagementId == plan.Engagement.Id)
            {
                _engagementId = int.MinValue;
                _drawn.Clear();
            }
        }

        // A drawn group: its lane's samples (LaneNetwork.SampleNm apart) and its point nearest the battle's, its escorts' hulls (the lane is
        // the group's Convoy.LaneKey).
        private sealed class TrafficGroup
        {
            public TaskForce Group;
            public List<GeoPoint> Samples;
            public GeoPoint At;
            public HashSet<int> Escorts;
        }
    }
}
