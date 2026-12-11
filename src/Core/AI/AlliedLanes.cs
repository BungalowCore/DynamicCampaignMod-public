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
    // ((1.0.5, B3) Hunts and covers earlier: the nearest fitting group hunts the raider and patrol aircraft from bases in reach search that
    // stretch; and a group covers the lane as soon as it is no longer secure (below 70 %) instead of below 50 %. His side's AI commanders on their lanes (sectors run by their commander, CommandTree.Automatic; RegionCommand
    // runs for none other, so the enemy's commanders (CommanderLanes) and the Admiralty's lane orders (Sim/AdmiraltyLanes) are as before):
    // - A raided stretch (RaidedStretches): a lane segment of his side whose middle lies in the sector (the cover job's ownership) that was
    //   attacked within Lanes.SinkingDays (the lanes' own record of sinkings and attacks, LaneState.Sinkings, matched to its segment as
    //   Lanes.Weigh matches it) or has a raider on it, within Lanes.CorridorNm of its line: a submarine his side holds as a contact (A1: the only
    //   submarines a truth view has) or an enemy surface group (not a known convoy) the commanders know, either seen within the lanes' own
    //   window (RouteDanger.KnownHours on the map's time, as the lanes count a threat).
    // - The hunt (RegionCommand.Jobs): one a stretch. A raider: its sector's intercept job ("intercept:<id>", given by the existing fit, odds and
    //   reach rules: an ASW group for a submarine) made for it when the sector had none (it lies across the sector's border, or his side's contact
    //   is older than the intercept's CampaignAI.LocateHours) and named for the stretch; only an attack: a Hunt box (InterceptBoxNm, the
    //   intercept's) at the stretch's last attack ("lanehunt:<segment>"), a place his side was told. The intercepts' stance gate and score as
    //   they are (their category's; the lanes' priority for an attack alone).
    // - The line (RegionCommand.Give): the sector's order line with the job's words: a submarine "hunt the submarine raiding the X lane"; a
    //   surface group his side holds "hunt <its name> on the X lane"; one it does not hold "hunt the raider on the X lane" when his side was
    //   told of an attack on the stretch, else "hunt on the X lane"; an attack alone "hunt on the X lane". Inside his post, and outside it when
    //   one of the lanes through the stretch runs to or from a base of his post (FeedsHisPost).
    // - The air (BaseCommand.Search): the 12-hourly search goes to the nearest raided stretch in reach of an Automatic sector instead of toward
    //   the enemy's naval base (a known submarine still first, as before), with a datum's two patrol aircraft.
    // - Covers (AlliedCoverBelow): given below Lanes.SecureAt; the enemy's own hysteresis (CommanderLanes: let go once secure with no submarine
    //   or surface group known there, Threatened; not covered again for LaneCoverRespiteHours unless below CoverBelow).
    internal sealed partial class Commander
    {
        // ((B3) The allies' lane cover threshold: the lanes' "secure" mark (the enemy's commanders and the Admiralty keep CoverBelow).)
        public const double AlliedCoverBelow = Sim.Lanes.SecureAt;

        // (The tests' switch for the whole of B3: off, the sectors' lanes as before.)
        internal static bool AlliedLaneHunts = true;

        internal sealed class RaidedStretch
        {
            public LaneSegment Segment;
            public KnownEnemy Raider;
            // (Its last attack within SinkingDays, where the lanes recorded it; null: none.)
            public GeoPoint? Attacked;
            public string What;
        }

        // (Made once a round and region (and view kind): Jobs, the Career standing order and the bases' searches all read it.)
        private readonly Dictionary<(int, bool), List<RaidedStretch>> _raided = new Dictionary<(int, bool), List<RaidedStretch>>();
        private DateTime _raidedAt;

        // A sector's raided stretches (see the class), each with its raider (submarines first, then the nearest to its line; a raider on two
        // stretches the first's alone) and its job's words.
        internal List<RaidedStretch> RaidedStretches(SideView view, CommandNode region)
        {
            if (!ForPlayer || !AlliedLaneHunts || _seaLanes == null || region == null)
                return new List<RaidedStretch>();
            if (_raidedAt != _state.Now)
            {
                _raided.Clear();
                _raidedAt = _state.Now;
            }
            if (_raided.TryGetValue((region.Id, view.FogOfWar), out List<RaidedStretch> made))
                return made;
            made = new List<RaidedStretch>();
            LaneNetwork network = _seaLanes.Network;
            List<LaneSegment> ours = network.SegmentsOf(view.SideId).Where(s => InRegion(region, s.Mid)).OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
            if (ours.Count > 0)
            {
                List<KnownEnemy> raiders = view.Enemies.Where(e => (e.Kind == ContactKind.Submarine && HeldBySide(view, e) || e.Kind == ContactKind.Surface && !KnownConvoy(e))
                                                                   && Fresh(view, e, RouteDanger.KnownHours)).ToList();
                var lastAttack = new Dictionary<string, LaneSinking>(StringComparer.Ordinal);
                foreach (LaneSinking s in _state.SeaLanes.Sinkings.Where(s => s.SideId == view.SideId && (_state.Now - s.When).TotalDays <= Sim.Lanes.SinkingDays))
                    if (network.Nearest(view.SideId, s.At, Sim.Lanes.CorridorNm + LaneNetwork.SampleNm / 2) is LaneSegment hit
                        && (!lastAttack.TryGetValue(hit.Id, out LaneSinking was) || s.When > was.When))
                        lastAttack[hit.Id] = s;
                var taken = new HashSet<int>();
                foreach (LaneSegment segment in ours)
                {
                    KnownEnemy raider = raiders.Where(e => !taken.Contains(e.MoverId) && segment.DistanceNm(e.Position, Sim.Lanes.CorridorNm) <= Sim.Lanes.CorridorNm)
                        .OrderBy(e => e.Kind == ContactKind.Submarine ? 0 : 1).ThenBy(e => segment.DistanceNm(e.Position)).ThenBy(e => e.MoverId).FirstOrDefault();
                    GeoPoint? attacked = lastAttack.TryGetValue(segment.Id, out LaneSinking last) ? last.At : (GeoPoint?)null;
                    if (raider == null && attacked == null)
                        continue;
                    if (raider != null)
                        taken.Add(raider.MoverId);
                    string lane = StretchLaneName(segment);
                    string what = raider == null ? $"hunt on {lane}"
                        : raider.Kind == ContactKind.Submarine ? $"hunt the submarine raiding {lane}"
                        : HeldBySide(view, raider) ? $"hunt {EnemyName(view, raider)} on {lane}"
                        : attacked != null ? $"hunt the raider on {lane}" : $"hunt on {lane}";
                    made.Add(new RaidedStretch { Segment = segment, Raider = raider, Attacked = attacked, What = what });
                }
            }
            _raided[(region.Id, view.FogOfWar)] = made;
            return made;
        }

        // Whether a lane through `segment` runs to or from a base of his post (a port he commands, or one under his post: CommandTree.Inside):
        // then a hunt on it is said to him wherever its sector is.
        private bool FeedsHisPost(CommandTree tree, LaneSegment segment) => segment != null && segment.Lanes.Any(l => HisLane(tree, l));

        private static bool HisLane(CommandTree tree, SupplyLane lane) =>
            tree != null && tree.HasPost && new[] { lane.FromId, lane.ToId }.Any(id => id != null && tree.NodeOfBase(id) is CommandNode b && tree.Inside(b));

        // ((Never "the trunk of the X lane and 2 others") The one lane a stretch is named by, "the Yokosuka–Guam lane":
        // of the lanes through it the one running to or from a base of his post (HisLane), else the one whose destination has the highest
        // supply priority (LaneFlow.WeightOf of CampaignState.PriorityOf, the lane code's own weight), then by key.
        internal string StretchLaneName(LaneSegment segment)
        {
            if (segment == null || segment.Lanes.Count == 0)
                return Missions.LaneName(segment);
            SupplyLane named = segment.Lanes.OrderByDescending(l => HisLane(_state.Command, l)).ThenByDescending(l => LaneFlow.WeightOf(_state.PriorityOf(l.ToId)))
                .ThenBy(l => l.Key, StringComparer.Ordinal).First();
            return $"the {named.Name} lane";
        }

        // ((B3, the air) The nearest raided stretch of a sector its commander runs whose place (its raider his side holds, else its last attack,
        // else its middle) `source`'s maritime patrol aircraft reach, and that place; null: none. Not where a submarine group of ours at sea lies
        // within Lanes.CorridorNm of that place (nothing of the bases' own over our submarines).)
        private (RaidedStretch Stretch, GeoPoint At)? StretchToSearch(SideView view, CommandTree tree, AirSource source)
        {
            if (!ForPlayer || !AlliedLaneHunts || _seaLanes == null || tree == null)
                return null;
            List<TaskForce> boats = null;
            (RaidedStretch, GeoPoint)? best = null;
            double bestNm = double.MaxValue;
            foreach (CommandNode sector in tree.Nodes.Where(n => n.Level == CommandLevel.Sector && tree.Automatic(n)).OrderBy(n => n.Id))
                foreach (RaidedStretch r in RaidedStretches(ViewFor(view, sector), sector))
                {
                    GeoPoint at = r.Raider != null && HeldBySide(view, r.Raider) ? r.Raider.Position : r.Attacked ?? r.Segment.Mid;
                    double nm = GeoPoint.DistanceNm(source.At, at);
                    if (nm >= bestNm || !InReach(view, source, AirRole.Asw, at))
                        continue;
                    boats ??= _state.TaskForces.Where(t => t.SideId == view.SideId && t.AtSea && t.Ships.Count > 0 && Submarines(t)).ToList();
                    if (boats.Any(b => GeoPoint.DistanceNm(b.Position, at) <= Sim.Lanes.CorridorNm))
                        continue;
                    (best, bestNm) = ((r, at), nm);
                }
            return best;
        }
    }
}
