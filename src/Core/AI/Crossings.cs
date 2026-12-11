using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // ((Rework P8, package R1: full, plus the Atlantic reinforcements; NATO's big new groups for
    // Europe always sail from Norfolk or Halifax across the Atlantic, so the player can catch them in the GIUK gap or mid-ocean)
    // The crossings, for a campaign whose "ai" names "crossFrom" ports and "crossTo" sea regions (Red Storm Rising only), on the rhythm's plan:
    // - A big new group of a crossing navy (Cast.CrossingTemplate: a capital or surface action template of the "crossFrom" ports' navies) is
    //   never drawn for nor placed in a "crossTo" region by the everyday arrivals, the counters, the peaks or the distractions (Cast.Decide,
    //   Cast.Refusal, the last resort: CrossingBarred). Small groups, the European navies and the Mediterranean (no "crossTo" region) as today.
    // - The lead: once the first peak is over (the first comes without a new big group: nothing can have crossed yet), when the next peak's
    //   forecast less the sail to the farthest crossing base (CrossingLeadHours: its sea route at CrossingKnots, proposed) is now or past, and no crossing of the side still sails
    //   or waits, one crossing is decided for that peak (Cast.Decide, purpose Crossing, by the templates' weights) and made in port at Norfolk,
    //   else Halifax, through the cast's port test (Cast.MakeInPortRefusal: unseen, not starved). Both refused: it waits a plan; never made in
    //   front of him, never in Europe instead. One sunk is not replaced: none more for that peak (CrossingState.MadeFor).
    // - It sails (CrossingTask) for a naval base of its side in the crossing regions, the one nearest his strongest force there (re-aimed each
    //   plan: the base fell, he moved); a typhoon ahead stops it where it is for that plan (StormRules.Ahead; Commander.StormsAhead never
    //   turns it home). Arrived, it waits in that port (its ships' home now), a free group for the commander, who sends it at a peak as any
    //   group in reach (Commander.SendToShare). Never removed quietly until the first peak after it arrived is over (Cast.RemoveRefusal).
    // - A peak in a crossing region gets no new US or Canadian big group (CrossingBarred in Cast.Decide: its big American group can only be
    //   one that has crossed; Europe's navies' as today), and its strength target is cut by the strength of the crossings he sank whole since
    //   (Peak.CrossingCut, Rhythm.Measure).
    // - No naval base of the side left in the crossing regions: none decided, and one under way is released where it is (a free group).
    // Nothing per step: the records are looked at once a plan; the task gives its course once and again only when re-aimed.
    internal sealed partial class Rhythm
    {
        // ((R1, proposed) The speed a crossing's lead is reckoned at (its map speed is three times this). (Fix) 15, not 20: a
        // crossing group sails at about 16 kn (49 map kn measured, ACrossingsLeadCoversItsRoute).)
        public const double CrossingKnots = 15;

        // ((Fix) A crossing's lead in hours: the longest real sea route from the first "crossFrom" port to a naval base in the
        // crossing regions (any holder's: the data's places never move), at CrossingKnots map-scaled. Before, the straight line at 20 kn, short
        // of the real way (67 h against 78 h to Copenhagen), so a crossing came after its peak. Searched once (the routes never change), then
        // kept; the straight line where no route is found.)
        private double _crossingLeadNm = -1;

        internal double CrossingLeadHours()
        {
            if (_crossingLeadNm < 0)
            {
                BaseDefinition from = _state.Base(_state.Definition.ai?.crossFrom?.FirstOrDefault() ?? "");
                NavGrid nav = _context?.Orders?.Nav;
                double most = 0;
                if (from != null)
                    foreach (BaseDefinition b in _state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && Cast.CrossTo(_state, RegionKey(_state, _state.Position(b)))))
                    {
                        GeoPoint a = _state.Position(from), z = _state.Position(b);
                        double nm = GeoPoint.DistanceNm(a, z);
                        if (nav != null && nav.TrySnapToSea(a, out GeoPoint sa) && nav.TrySnapToSea(z, out GeoPoint sz) && nav.FindPath(sa, sz) is List<GeoPoint> path)
                        {
                            double way = 0;
                            for (int i = 1; i < path.Count; i++)
                                way += GeoPoint.DistanceNm(path[i - 1], path[i]);
                            nm = Math.Max(nm, way);
                        }
                        most = Math.Max(most, nm);
                    }
                _crossingLeadNm = most;
            }
            return _crossingLeadNm / (CrossingKnots * MapScale.ShipFactor);
        }

        // (The tests) Crossings made in port, and their ports refused.
        internal int CrossingsMade { get; private set; }
        internal int CrossingPortsRefused { get; private set; }

        // A group on a crossing of the side's, while it sails or waits, until the first peak after it arrived is over.
        public static bool Crossing(SideAiState ai, int groupId) =>
            ai?.Crossing != null && groupId != 0 && ai.Crossing.Records.Any(c => c.GroupId == groupId && !c.Released);

        private bool CrossingsRun => Cast.CrossingsOn && _state.Definition.ai?.crossTo?.Count > 0 && _state.Definition.ai?.crossFrom?.Count > 0;

        internal void Crossings(string sideId, SideAiState ai)
        {
            if (!CrossingsRun || !Cast.CrossingNavies(_state).Any(n => _state.Definition.Side(sideId)?.nations?.Contains(n) == true))
                return;
            CrossingState crossing = ai.Crossing;
            foreach (CrossingRecord record in crossing.Records.ToList())
                if (!Upkeep(sideId, ai, record))
                    crossing.Records.Remove(record);
            Lead(sideId, ai);
        }

        // One crossing seen to; false when its record is done with (sunk, merged, or past the first peak after it arrived).
        private bool Upkeep(string sideId, SideAiState ai, CrossingRecord record)
        {
            RhythmState r = ai.Rhythm;
            if (record.GroupId == 0)
                return MakeCrossing(sideId, ai, record) || ai.Arrivals.Any(a => a.Id == record.ArrivalId && a.GroupId == 0);
            if (!(_state.TaskForces.FirstOrDefault(t => t.Id == record.GroupId) is TaskForce group))
            {
                // (Gone: its ships merged into another group of the side are still afloat; else he sank it. Struck off either way, its strength
                // charged to the next peak in a crossing region only when sunk before it was released.)
                bool afloat = _state.TaskForces.Any(t => t.SideId == sideId && t.Ships.Any(s => record.Hulls.Contains(s.Id)));
                if (!afloat && !record.Released)
                {
                    ai.Crossing.SunkStrength += record.Strength;
                    ai.Crossing.Sunk++;
                }
                return false;
            }
            if (record.ArrivedAt != default)
            {
                if (!record.Released && r.Peaks > record.ArrivedPeaks)
                    record.Released = true;
                return !record.Released;
            }
            if (!group.AtSea && group.PortId == record.ToBaseId)
            {
                // (Arrived: it waits there, its ships' home now, free for the commander.)
                record.ArrivedAt = _state.Now;
                record.ArrivedPeaks = r.Peaks;
                foreach (Hull hull in group.Ships)
                    hull.HomeId = record.ToBaseId;
                ai.Tasks.RemoveAll(t => t is CrossingTask && t.MoverId == group.Id);
                return true;
            }
            AiTask task = ai.TaskOf(group.Id);
            // (Its way taken by something else, a battle's way home: left to it; given its crossing again once free.)
            if (task != null && !(task is CrossingTask))
                return true;
            BaseDefinition aim = CrossingAim(sideId, ai, group);
            // ((Fix) No naval base of its side left in the crossing regions: nowhere to cross to. Released where it is, a free group
            // (its crossing task dropped), so it neither waits in port for ever nor blocks the next crossing.)
            if (aim == null)
            {
                ai.Tasks.RemoveAll(t => t is CrossingTask && t.MoverId == group.Id);
                record.Released = true;
                return false;
            }
            var sail = task as CrossingTask;
            if (sail == null)
            {
                sail = new CrossingTask { MoverId = group.Id, Id = _state.NextId(), Since = _state.Now };
                ai.Tasks.Add(sail);
            }
            if (sail.ToBaseId != aim.id)
            {
                sail.ToBaseId = aim.id;
                sail.Ordered = false;
            }
            record.ToBaseId = aim.id;
            // ((W3's crossing rule) A typhoon ahead: it stops where it is for this plan, never runs for port.)
            if (group.AtSea && StormRules.Enabled && _context?.Air?.Weather?.Sample is Func<GeoPoint, DateTime, WeatherSample> sample
                && StormRules.Ahead(sample, group, Movement.MapKnots(group), _state.Now, CarrierGroup(group), out _) != null)
            {
                group.Route.Clear();
                group.DestinationPortId = null;
                sail.HeldUntil = _state.Now.AddHours(CampaignAI.PlanEveryHours);
                sail.Ordered = false;
                CrossingStormHeld++;
            }
            return true;
        }

        // (The tests) Plans a crossing was held by a typhoon ahead.
        internal int CrossingStormHeld { get; private set; }

        private bool CarrierGroup(TaskForce t) => t.Ships.Any(h => CarrierAir.IsCarrier(_catalog, _catalog.Ship(h.UnitIni), h));

        // Where a crossing sails: a naval base of its side in the crossing regions, the one nearest his strongest force at sea in those regions
        // (none at sea there: the one nearest the crossing). Null: none left.
        private BaseDefinition CrossingAim(string sideId, SideAiState ai, TaskForce group)
        {
            List<BaseDefinition> bases = _state.Definition.bases.Where(b => b.kind == BaseKind.NavalBase && _state.OwnerOf(b.id) == sideId
                                                                            && Cast.CrossTo(_state, RegionKey(_state, _state.Position(b)))).ToList();
            if (bases.Count == 0)
                return null;
            RegionPace his = ai.Rhythm.Pace.Values.Where(p => Cast.CrossTo(_state, p.Region) && p.StrongestId != 0)
                .OrderByDescending(p => p.StrongestStrength).ThenBy(p => p.Region, StringComparer.Ordinal).FirstOrDefault();
            GeoPoint near = his?.StrongestAt ?? group.Position;
            return bases.OrderBy(b => GeoPoint.DistanceNm(_state.Position(b), near)).ThenBy(b => b.id, StringComparer.Ordinal).First();
        }

        // The pending crossing made in port at the first "crossFrom" port that passes the port test (true: made).
        private bool MakeCrossing(string sideId, SideAiState ai, CrossingRecord record)
        {
            Arrival arrival = ai.Arrivals.FirstOrDefault(a => a.Id == record.ArrivalId && a.GroupId == 0);
            if (arrival == null)
                return false;
            foreach (string id in _state.Definition.ai.crossFrom)
            {
                BaseDefinition port = _state.Base(id);
                if (port == null || _cast.MakeInPortRefusal(sideId, port) != null)
                {
                    CrossingPortsRefused++;
                    continue;
                }
                TaskForce group = _cast.PlaceInPort(arrival, port);
                if (group == null)
                    continue;
                CrossingsMade++;
                record.GroupId = group.Id;
                record.MadeAt = _state.Now;
                record.Strength = StrengthOf(group);
                record.Hulls.AddRange(group.Ships.Select(s => s.Id));
                if (CrossingAim(sideId, ai, group) is BaseDefinition aim)
                {
                    record.ToBaseId = aim.id;
                    ai.Tasks.RemoveAll(t => t.MoverId == group.Id);
                    ai.Tasks.Add(new CrossingTask { MoverId = group.Id, Id = _state.NextId(), Since = _state.Now, ToBaseId = aim.id });
                }
                return true;
            }
            return false;
        }

        // The next crossing decided when its lead is reached (see the class).
        private void Lead(string sideId, SideAiState ai)
        {
            RhythmState r = ai.Rhythm;
            CrossingState crossing = ai.Crossing;
            int forPeak = r.Peaks + 1;
            if (r.Peaks < 1 || crossing.MadeFor >= forPeak || crossing.Records.Any(c => !c.Released) || _state.WarWill.TalksOpen)
                return;
            BaseDefinition from = _state.Base(_state.Definition.ai.crossFrom[0]);
            if (from == null)
                return;
            // ((Fix) No naval base of the side left in the crossing regions: no crossing decided.)
            if (!_state.Definition.bases.Any(b => b.kind == BaseKind.NavalBase && _state.OwnerOf(b.id) == sideId && Cast.CrossTo(_state, RegionKey(_state, _state.Position(b)))))
                return;
            if (ForecastPeak(sideId, ai).AddHours(-CrossingLeadHours()) > _state.Now)
                return;
            string region = RegionKey(_state, _state.Position(from));
            Arrival arrival = _cast.Decide(sideId, region == "" ? null : region, ArrivalPurpose.Crossing, inPort: true, portId: from.id,
                allow: t => Cast.CrossingTemplate(_state, t), lastResort: false);
            if (arrival == null)
                return;
            crossing.MadeFor = forPeak;
            var record = new CrossingRecord { ArrivalId = arrival.Id, ForPeak = forPeak };
            crossing.Records.Add(record);
            MakeCrossing(sideId, ai, record);
        }
    }

    // ((Rework P8, package R1) A side's crossings: each one's record, the peak the last was decided for (one a peak; one sunk is not replaced),
    // and the strength of those he sank not yet taken off a peak in a crossing region (Rhythm.Measure). Empty in an older save.)
    internal sealed class CrossingState
    {
        public readonly List<CrossingRecord> Records = new List<CrossingRecord>();
        public int MadeFor, Sunk;
        public double SunkStrength;
    }

    // ((R1) One crossing: its arrival (until made) and group, its ships, the peak it was decided for, when it was made, the base it sails for,
    // when it arrived and the peaks counted then (released once the next is over), its strength when made, and whether the player was told of
    // its sailing (IntelReports' sailed line).)
    internal sealed class CrossingRecord
    {
        public int ArrivalId, GroupId, ForPeak;
        public readonly List<int> Hulls = new List<int>();
        public DateTime MadeAt, ArrivedAt;
        public int ArrivedPeaks = -1;
        public string ToBaseId;
        public double Strength;
        public bool Released, Told;
    }

    // ((R1) A crossing's way across: out of its port, a course for its base (ToBaseId), entered on arrival; given again only when re-aimed or
    // when its course ran out short; held where it is while a typhoon lies ahead (HeldUntil, set by the rhythm). Over once in port there.)
    internal sealed class CrossingTask : AiTask
    {
        public string ToBaseId;
        public bool Ordered;
        public DateTime HeldUntil;

        public override string Describe(CampaignState state) => $"{TaskForce(state)?.Name}: crossing to {state.Base(ToBaseId)?.name}";

        public override bool Execute(AiContext context)
        {
            TaskForce group = TaskForce(context.State);
            BaseDefinition to = context.State.Base(ToBaseId);
            if (group == null || to == null)
                return false;
            if (!group.AtSea && group.PortId == ToBaseId)
                return false;
            if (context.State.Now < HeldUntil)
                return true;
            if (group.AtSea && group.Route.Count == 0)
                Ordered = false;
            if (Ordered)
                return true;
            if (context.State.Now < RetryAt)
                return true;
            if (!ToSea(context, group))
                return true;
            Ordered = context.Orders.SetCourse(group, context.State.Position(to), append: false) == null;
            // ((Fix) No course, or one that ends where it is: searched again a plan later, not every step.)
            if (!Ordered || group.AtSea && group.Route.Count == 0)
            {
                RetryAt = context.State.Now.AddHours(CampaignAI.PlanEveryHours);
                Searches++;
            }
            return true;
        }

        // (Fix) When a failed course may be searched for again (saved; default at once); (the tests) the failed searches.
        public DateTime RetryAt;
        [NonSerialized] internal int Searches;
    }
}
