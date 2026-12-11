using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

namespace DynamicCampaignMod.Core.AI
{
    // (Rework P5, package A: the surprise submarine battle, meant to be a battle with nothing on the
    // map, a surprise sub ambush) The game master's surprise submarine: a real TaskForce for the length of one contact only.
    // - The record (A2): one HiddenSub per task force of his and day rolled (RhythmState.HiddenSubs), a met one kept FleetGapDays; the decided one
    //   waits as RhythmState.HiddenSubDue for the next free Contacts step. The decision on the plan is package B's; Due is its seam (and the tests').
    // - Place (A4): at the Contacts step with no contact pending (CampaignSim), after Detect found none: the boat made StartNm ahead of his group on his
    //   heading turned OffsetDeg, on water a submarine can be in, flagged TaskForce.HiddenSub, no route, no task, no commander, never through the
    //   cast; the contact between his group and the boat opened at once (Battles.Open, which chains in no other enemy mover): no sweep, no
    //   Admiralty step and no AI plan ever sees it. Pre-empted (an approach contact, a real contact or a decided victory took the step), it waits for the next free step; his group by then stopped, in port,
    //   in a fight, merging, leaving port, run by an automatic commander (the plan's cheap gates, Gates) or the day over, it lapses; no water, it lapses.
    // - Gone (A6): after its battle (Battles.Fought, subscribed last) and, as a net, at the top of every step for a boat no pending contact holds
    //   (a contact parted, abandoned, or an apply that threw): off the map, out of every memory, intel and pair. Nothing of it stays.
    // Never for the player's commanders, the allied AI, the tutorial or a side before its takeover (Rhythm.RunsFor).
    internal sealed partial class HiddenSubs
    {
        // ((One a week at most) At most one every FleetGapDays across his whole fleet, rolling from the side's last met boat (package
        // B's gate); a met record is kept as long, the longer of that and the seam's Rhythm.SubmarineSeamDays.) ((Numbers 1 and 3) The start, 15-25
        // nm ahead, up to 20 deg either side; on land, the drawn angle, then dead ahead, each NearerStepNm nearer down to MinStartNm.)
        public const int FleetGapDays = 7;
        public const double MinStartNm = 15, MaxStartNm = 25, MostOffsetDeg = 20, NearerStepNm = 2.5;
        // ((Only what is within 50 nm) Who joins on his side in the boat's battle: his task forces and his flights in the air within
        // JoinNm of the struck task force (Battles.HiddenReach); no sorties from his fields; his fields and shore defences only within it.)
        public const double JoinNm = 50;

        private readonly CampaignState _state;
        private readonly IUnitCatalog _catalog;
        private readonly Battles _battles;
        private readonly CampaignAI _ai;
        private readonly List<Mover> _movers = new List<Mover>();

        public HiddenSubs(CampaignState state, IUnitCatalog catalog, Battles battles, CampaignAI ai)
        {
            _state = state;
            _catalog = catalog;
            _battles = battles;
            _ai = ai;
        }

        // --- The record (A2) ------------------------------------------------------------------------------------------------------------

        // (The seam for package B, and the tests') `record` decided now: its DecidedAt, and the side's marker set to it for the next free Contacts
        // step. Added to the side's records if new. Nothing when the side already has one due or a boat in its contact.
        internal static bool Due(CampaignState state, SideAiState ai, HiddenSub record)
        {
            RhythmState r = ai.Rhythm;
            if (r.HiddenSubDue != null || r.HiddenSubGroup != 0)
                return false;
            if (!r.HiddenSubs.Contains(record))
                r.HiddenSubs.Add(record);
            record.Hit = true;
            record.DecidedAt = state.Now;
            if (record.DueAt == default)
                record.DueAt = state.Now;
            r.HiddenSubDue = record.KeyOf();
            return true;
        }

        // A record for `his` today with the boat drawn (start, offset, classes, its base and nation): what package B's draw makes.
        internal static HiddenSub RecordFor(CampaignState state, TaskForce his, double startNm, double offsetDeg, IEnumerable<string> classes, string baseId, string nation)
        {
            var record = new HiddenSub
            {
                TaskForceId = his.Id, LeadHullId = his.Ships.Count > 0 ? his.Ships[0].Id : 0, Day = state.Now.Date, StartNm = startNm, OffsetDeg = offsetDeg,
                BaseId = baseId, Nation = nation,
            };
            record.HullIds.AddRange(his.Ships.Select(h => h.Id));
            record.Classes.AddRange(classes);
            return record;
        }

        // (Rhythm.Forget, at the side's plan) Records past their keep dropped: a met one after FleetGapDays, any other once its day is over;
        // never the one due nor one whose boat is in its contact. ((Package B) A hit not met is kept until Run has said why it lapsed (its Why),
        // a day at most past its own.)
        internal static void Forget(CampaignState state, RhythmState r)
        {
            if (r.HiddenSubs.Count == 0)
                return;
            r.HiddenSubs.RemoveAll(h => h.GroupId == 0 && h.KeyOf() != r.HiddenSubDue
                                        && (h.MetAt != default ? (state.Now - h.MetAt).TotalDays >= FleetGapDays
                                                : state.Now >= h.Day.AddDays(1) && (!h.Hit || h.Why != null || state.Now >= h.Day.AddDays(2))));
        }

        // The decided record lapses: why kept, the marker cleared.
        private static void Lapse(RhythmState r, HiddenSub record, string why)
        {
            if (record != null)
                record.Why = why;
            r.HiddenSubDue = null;
        }

        // --- The boat made and the contact opened (A4) -----------------------------------------------------------------------------------

        // (CampaignSim, Contacts, no contact pending) The first game master side's decided boat met now: its contact, or null (none due, waiting,
        // or lapsed). One comparison a side a step when none is due.
        public Engagement Place()
        {
            foreach (KeyValuePair<string, SideAiState> side in _state.AiSides)
            {
                RhythmState r = side.Value?.Rhythm;
                if (r?.HiddenSubDue == null)
                    continue;
                HiddenSub record = r.HiddenSubs.FirstOrDefault(h => h.KeyOf() == r.HiddenSubDue);
                if (record == null || !Rhythm.RunsFor(_state, side.Key))
                {
                    Lapse(r, record, "not run");
                    continue;
                }
                TaskForce his = Rhythm.Recorded(_state, record.TaskForceId, record.LeadHullId);
                if (Refusal(his, record, side.Value) is string why)
                {
                    Lapse(r, record, why);
                    continue;
                }
                // ((P5) A boat that waited a step (a real contact or a landing approach came first): the waters looked at again
                // where he is now, as the plan's B3 did; out of them it lapses.)
                if (record.DecidedAt < _state.Now && !(WatersAt(side.Key, his.SideId, his.Position) is Waters))
                {
                    Lapse(r, record, "out of waters");
                    continue;
                }
                // ((P5) Less than MinStartNm of route left ahead of him (he stops at his last waypoint or enters port sooner):
                // no room for the boat ahead of him.)
                if (RoomAheadNm(his) < MinStartNm)
                {
                    Lapse(r, record, "no room ahead");
                    continue;
                }
                if (!(Ahead(his, record) is GeoPoint at))
                {
                    Lapse(r, record, "no water");
                    continue;
                }
                TaskForce boat = Make(side.Key, record, at);
                if (boat == null)
                {
                    Lapse(r, record, "no boat");
                    continue;
                }
                _movers.Clear();
                _state.MoversInto(_movers);
                Engagement contact = _battles.Open(his, boat, GeoPoint.DistanceNm(his.Position, boat.Position), _movers);
                record.MetAt = _state.Now;
                // ((Rework P6, D6) His day's surprise.)
                Rhythm.Surprise(_state, side.Value, his);
                record.GroupId = boat.Id;
                record.Why = null;
                r.HiddenSubGroup = boat.Id;
                r.HiddenSubDue = null;
                return contact;
            }
            return null;
        }

        // Why `his` can't meet the decided boat now (null: he can): its day over, or one of the plan's cheap gates (HiddenSubs.Gates: gone, in
        // port, a convoy, submarines, stopped, leaving port, merging, in a fight or within the hour after one, not his command, an automatic
        // commander's, quiet). (A contact pending: Place is not called.)
        private string Refusal(TaskForce his, HiddenSub record, SideAiState ai)
        {
            if (his == null || his.Ships.Count == 0)
                return "gone";
            if (_state.Now >= record.Day.AddDays(1))
                return "the day is over";
            return Gates(his, ai);
        }

        // ((Number 1) "Ahead as he sees it on the screen") The boat's point: StartNm from him along his heading now (the bearing to his route's
        // first point) turned OffsetDeg; on land (not open water at a submarine's keel), the drawn angle then dead ahead at each NearerStepNm
        // nearer down to MinStartNm; still land: null.
        // ((Rule 2: never astern) A route point within TurnNm of him (he turns there within the step) gives no heading: the
        // first one beyond it does, so a sharp turn at it leaves the boat ahead of his new leg, not on the old one.)
        public const double TurnNm = 1;

        // ((P5) Never beyond where he stops: the start capped at the room ahead of him (RoomAheadNm); less than MinStartNm:
        // null (Place lapses it "no room ahead" first).)
        internal GeoPoint? Ahead(TaskForce his, HiddenSub record)
        {
            if (his.Route.Count == 0)
                return null;
            double left = RoomAheadNm(his);
            if (left < MinStartNm)
                return null;
            GeoPoint toward = his.Route[0].Point;
            foreach (var point in his.Route)
            {
                toward = point.Point;
                if (GeoPoint.DistanceNm(his.Position, toward) > TurnNm)
                    break;
            }
            double heading = GeoPoint.BearingDeg(his.Position, toward);
            for (double nm = Math.Min(left, Math.Max(MinStartNm, record.StartNm)); nm >= MinStartNm - 1e-9; nm -= NearerStepNm)
                foreach (double turn in record.OffsetDeg == 0 ? new[] { 0.0 } : new[] { record.OffsetDeg, 0.0 })
                {
                    GeoPoint at = GeoPoint.Offset(his.Position, (heading + turn + 360) % 360, nm);
                    if (_ai.Cast.WaterRefusal(at, submarine: true) == null)
                        return at;
                }
            return null;
        }

        // (The room ahead of him: the route he has left (RouteLeftNm), capped at the straight line to its end, so a route
        // that turns back on itself (a leg out and a leg home) puts no boat out where he will not sail. Accepted: a short
        // first leg and a long turn away (5 nm east, then 30 nm north) can still put the boat on the first leg's line past his turn; "ahead" stays
        // his heading on the screen.)
        internal static double RoomAheadNm(TaskForce his) =>
            his.Route.Count == 0 ? 0 : Math.Min(RouteLeftNm(his), GeoPoint.DistanceNm(his.Position, his.Route[his.Route.Count - 1].Point));

        // The length of route he has left: from him to its first point, then point to point to its end (great circle). No route: 0.
        internal static double RouteLeftNm(TaskForce his)
        {
            double nm = 0;
            GeoPoint from = his.Position;
            foreach (var point in his.Route)
            {
                nm += GeoPoint.DistanceNm(from, point.Point);
                from = point.Point;
            }
            return nm;
        }

        // The boat's group at `at`: its hulls of the record's classes named, in their class's loadout of the year, filled (CareerStarts' order),
        // homed on the record's base; no route, no task, no commander, no stores target raised; flagged HiddenSub. Null: no class known.
        private TaskForce Make(string sideId, HiddenSub record, GeoPoint at)
        {
            var boat = new TaskForce { Id = _state.NextId(), SideId = sideId, HiddenSub = true, Position = at, SailedFrom = record.BaseId };
            foreach (string unit in record.Classes)
            {
                if (!(_catalog.Ship(unit) is ShipSpec spec))
                    continue;
                var hull = new Hull { Id = _state.NextShipId(), UnitIni = unit, HomeId = record.BaseId };
                Shipyards.NameHull(_state, _catalog, hull, sideId);
                Shipyards.HullLoadout(_catalog, hull, _state.Now.Year);
                Logistics.Fill(hull, spec);
                boat.Ships.Add(hull);
            }
            if (boat.Ships.Count == 0)
                return null;
            boat.Name = boat.Ships[0].Name;
            boat.SpeedKnots = Logistics.SpeedOf(boat, _catalog);
            string fallback = record.Nation ?? _state.NationOf(sideId, record.BaseId != null ? _state.Base(record.BaseId)?.nation : null);
            boat.Nation = Flags.OfTaskForce(_state, _catalog, boat, fallback);
            _state.TaskForces.Add(boat);
            return boat;
        }

        // --- It is gone (A6) ------------------------------------------------------------------------------------------------------------

        // (Battles.Fought, subscribed last in CampaignSim) A battle with the boat in it: gone, so the map after it never shows it.
        public void AfterBattle(BattlePlan plan)
        {
            if (plan?.Engagement == null)
                return;
            foreach (SideAiState ai in _state.AiSides.Values)
            {
                int group = ai?.Rhythm.HiddenSubGroup ?? 0;
                if (group != 0 && (plan.Engagement.Contacts.Any(m => m.Id == group) || plan.Units.Any(u => u.TaskForce?.Id == group)))
                    Gone(group, "after its battle");
            }
        }

        // (CampaignSim, at the top of every step, before the AI and the sweep) The net: a boat no pending contact holds is gone (a contact parted,
        // abandoned, or an apply that threw: none raised Fought). One comparison a side a step.
        public void Net()
        {
            foreach (SideAiState ai in _state.AiSides.Values)
            {
                int group = ai?.Rhythm.HiddenSubGroup ?? 0;
                if (group != 0 && !(_state.PendingEngagement is Engagement pending && pending.Contacts.Any(m => m.Id == group)))
                    Gone(group, "its contact over");
            }
        }

        // The boat `groupId` gone, idempotent (ApplyLosses may have taken it sunk whole): off the map; its tasks and every chase of it in every
        // side's memory (his commanders' too), their leads of it; its marks in every side's rhythm and memory (Retreated, BeatenAt, NoUseSince,
        // JobDone, FoughtAt, GaveUpChase, CommittedIn); every side's contact, datum and sighting of it, and what it spotted; every pair with it
        // (Disengaged, Fought, BrokeAway); his commanders' first-known times of it (CommandNode.KnownSince); the marker and the record's group. Not
        // Cast.Leaving: it is no quiet leave.
        public void Gone(int groupId, string why)
        {
            if (groupId == 0)
                return;
            // ((Rework P7, package F) A boat still afloat is only taken off the map: her name may return (HullNames.Removed); one he
            // sank was kept as sunk where the kill was logged.)
            foreach (TaskForce boat in _state.TaskForces.Where(t => t.Id == groupId && t.HiddenSub))
                foreach (Hull hull in boat.Ships)
                    HullNames.Removed(_state, boat.SideId, hull);
            _state.TaskForces.RemoveAll(t => t.Id == groupId && t.HiddenSub);
            string mine = groupId + ":", theirs = ":" + groupId;
            // (Every side's memory: the game master's, and his commanders' (CommandTree.Memory): tasks of it or chasing it, leads.)
            foreach (SideAiState ai in _state.AiSides.Values.Append(_state.Command?.Memory))
            {
                if (ai == null)
                    continue;
                ai.Tasks.RemoveAll(t => t.MoverId == groupId || t is InterceptTask chase && chase.TargetId == groupId);
                ai.SubLeads.RemoveAll(l => l.MoverId == groupId);
                ai.Retreated.Remove(groupId);
                foreach (string key in ai.GaveUpChase.Keys.Where(k => k.StartsWith(mine, StringComparison.Ordinal) || k.EndsWith(theirs, StringComparison.Ordinal)).ToList())
                    ai.GaveUpChase.Remove(key);
                RhythmState r = ai.Rhythm;
                r.BeatenAt.Remove(groupId);
                r.NoUseSince.Remove(groupId);
                r.JobDone.Remove(groupId);
                r.CommittedIn?.Remove(groupId);
                foreach (string key in r.FoughtAt.Keys.Where(k => k.StartsWith(mine, StringComparison.Ordinal) || k.EndsWith(theirs, StringComparison.Ordinal)).ToList())
                    r.FoughtAt.Remove(key);
                if (r.HiddenSubGroup == groupId)
                    r.HiddenSubGroup = 0;
                foreach (HiddenSub record in r.HiddenSubs)
                    if (record.GroupId == groupId)
                    {
                        record.GroupId = 0;
                        record.Why = why;
                    }
            }
            foreach (SideIntel intel in _state.Intel.Values)
            {
                intel.Contacts.Remove(groupId);
                intel.Datums.Remove(groupId);
                intel.Spotted.Remove(groupId);
                intel.SpottedBy.Remove(groupId);
                foreach (int seen in intel.SpottedBy.Where(p => p.Value == groupId).Select(p => p.Key).ToList())
                    intel.SpottedBy.Remove(seen);
            }
            // ((P5) His automatic commanders' memory of when they first knew it (CommandNode.KnownSince).)
            if (_state.Command != null)
                foreach (CommandNode node in _state.Command.Nodes)
                    node.KnownSince.Remove(groupId);
            _state.Disengaged.RemoveAll(d => d.A == groupId || d.B == groupId);
            _state.Fought.RemoveAll(f => f.A == groupId || f.B == groupId);
            _state.BrokeAway.RemoveAll(b => b.MoverId == groupId);
        }
    }

    // (Rework P5, A2) One surprise submarine's record (RhythmState.HiddenSubs): his task force, its lead hull and its ships then (the seam with
    // P4's submarine ahead goes by his ships: Falls), the day rolled, when due, decided and met; whether the day's roll hit; the boat drawn (its
    // start, its turn off his heading, its classes, its base and nation); its group while its contact lasts (0 none); why it lapsed or went.
    internal sealed class HiddenSub
    {
        public int TaskForceId, LeadHullId;
        public readonly List<int> HullIds = new List<int>();
        public DateTime Day, DueAt, DecidedAt, MetAt;
        public bool Hit;
        public double StartNm, OffsetDeg;
        public readonly List<string> Classes = new List<string>();
        public string BaseId, Nation;
        public int GroupId;
        public string Why;
        // ((Rework P5, B5) A hit due and not yet decided: the last gate that held it at a plan ("fleet gap", "quiet", "stopped", ...), the
        // reason kept when it lapses at midnight (Why "lapsed"). Null in a save from before.)
        public string Held;

        // Its key (RhythmState.HiddenSubDue): his lead hull and the day.
        public string KeyOf() => $"{LeadHullId}:{Day:yyyyMMdd}";

        // Whether it falls on `his` now: the same task force, or one holding its lead hull or any of its ships then.
        public bool Falls(TaskForce his) =>
            his != null && (TaskForceId == his.Id || his.Ships.Any(h => h.Id == LeadHullId || HullIds.Contains(h.Id)));
    }
}
