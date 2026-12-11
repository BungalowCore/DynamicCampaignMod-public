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
    // (Rework P4, package B-a: getting ahead of him, the counter share) The game master
    // gets ahead of him, on the plan clock only, for a side it runs for after its takeover (Rhythm.Run's sides; the commander's sends of a side
    // RunsFor, never ForPlayer):
    // - His route (Ahead): for a surface task force of his at sea with a plotted route that has stood unchanged since the plan before
    //   (RhythmState.RouteSeen, SeeRoutes in Measure: what is left of his waypoints, his route's end and the port it ends in; passing a waypoint
    //   is no change), points every Cast.ApproachStepNm along what is left of it, each with his hours to it at his map speed (Movement.MapKnots,
    //   the weather's cap included), kept for the minute. A course plotted a minute ago is never waited on.
    // - The ambush (B1): when a group is sent at him (Commander.SendToShare) or an arrival drawn at him (Draw: Everyday, a peak's) and his slot
    //   is free (no move of the side at that task force within the Back hours: RhythmState.Ambushes, by his ships, so a split or a merge
    //   gives no fresh slot), a roll at the Counter share (AmbushRoll: his task force, the group's or arrival's id, the minute) decides: on it,
    //   the group waits ahead instead of chasing; off it, it chases and the slot stays free. A wait point (WaitPoints) is a point of his route at
    //   least AmbushAheadNm ahead of him, on open water, never within Cast.ClearNm of a base of his, of the line from any group of his to its
    //   nearest base (Cast.Corridor) nor of the line to the base of his his route ends at; the route's end only when it is not his (60 nm short
    //   of a port); clear of every group of his by the pair's contact range plus WaitGateNm. A group at sea takes the nearest it reaches
    //   AmbushLeadHours before him; an arrival the nearest that passes the whole sea test for its classes (Cast.SeaRefusal: 300 nm from his
    //   movers, unseen), sailing from the nearest supplied port of its side in that sea, its kind by the waters there (open ocean: submarines).
    // - The wait (B2): InterceptTask.WaitAt; it ends at the plan (WaitEnds, Commander.Waits) when his route no longer passes within
    //   AmbushTurnNm of the point, he enters port, he would reach it AmbushSlipHours later than reckoned, or AmbushOverHours after he should
    //   have: a plain chase, never set again (the slot is used).
    // - The warning (B3): ((Rework P7, package C: a warning only for peaks and landings) gone: no roll,
    //   no flag, no report on its group.)
    // - P5's surprise submarine (B4; Rework P5, A1): a submarine's ambush set at a task force of his (by his ships) and a surprise submarine
    //   of P5's met by one (HiddenSubs' met records, by his ships) never fall on one task force within SubmarineSeamDays (SubmarineAhead,
    //   SubmarineBarred).
    // - Her way out (B5): his carrier's strike on a base of the side (A4's CarrierStruck) is answered on a counter roll at her by a submarine
    //   waiting ahead on her route (Answer's WayOut: a free attack submarine first, else an arrival), no ambush roll, her slot used.
    internal sealed partial class Rhythm
    {
        // ((B1, B2; "Numbers chosen by the plan" 1 and 2) How far ahead of him a wait point lies at least, how long before him a group must reach
        // it; when the wait ends (his route no longer within AmbushTurnNm of it, AmbushSlipHours late, AmbushOverHours past his time there); how
        // long an ambush is kept after its end (P7 reads it); the common gate's slack beyond the pair's contact range; how far short of a port
        // the route's end is tried; P5's days; how far along his route is read; how near its point an arrival counts as placed there.
        public const double AmbushAheadNm = Cast.ClearNm, AmbushLeadHours = 1, AmbushTurnNm = 50, AmbushSlipHours = 2, AmbushOverHours = 3, AmbushKeepHours = 48,
                            WaitGateNm = 20, DestinationShortNm = 60, SubmarineSeamDays = 4, AheadMostNm = 2400, WaitPlacedNm = 5;

        // One point ahead on his route: where, how far along it, his hours to it, whether it is the route's end (or 60 nm short of its port).
        internal readonly struct AheadPoint
        {
            public readonly GeoPoint At;
            public readonly double Nm, Hours;
            public readonly bool Last;

            public AheadPoint(GeoPoint at, double nm, double hours, bool last)
            {
                At = at;
                Nm = nm;
                Hours = hours;
                Last = last;
            }
        }

        // --- His route ----------------------------------------------------------------------------------------------------------------

        // What is left of his route as the rhythm keeps it: each waypoint of his still ahead, the route's end, the port it ends in.
        internal static List<long> RouteKeys(TaskForce t)
        {
            var keys = new List<long>();
            foreach (RoutePoint p in t.Route)
                if (p.IsWaypoint)
                    keys.Add(Key(p.Point));
            if (t.Route.Count > 0)
                keys.Add(Key(t.Route[t.Route.Count - 1].Point));
            keys.Add(t.DestinationPortId == null ? 0 : GroupTemplates.Seed("port:" + t.DestinationPortId));
            return keys;
        }

        private static long Key(GeoPoint p) => (long)Math.Round(p.Lat * 1000) * 1000003L + (long)Math.Round(p.Lon * 1000);

        // `now` is what is left of `was`: the same, or `was` less waypoints he has passed.
        private static bool Suffix(List<long> was, List<long> now) =>
            now.Count <= was.Count && was.Skip(was.Count - now.Count).SequenceEqual(now);

        // ((P4: a course plotted a minute ago is never waited on) Waypoints he passed, not ones a
        // re-plot cut: what is left of his route may be shorter since it was last seen by no more than he sailed meanwhile at his map speed plus
        // PassedSlackNm (cutting his leading waypoints for a straight course to the same end shortens it by far more). A record of an older
        // save, with no length kept, as before.)
        public const double PassedSlackNm = 10;

        internal static double LeftNm(TaskForce t)
        {
            double nm = 0;
            GeoPoint previous = t.Position;
            foreach (RoutePoint p in t.Route)
            {
                nm += GeoPoint.DistanceNm(previous, p.Point);
                previous = p.Point;
            }
            return nm;
        }

        private bool Kept(SeenRoute seen, TaskForce t, List<long> keys)
        {
            if (!Suffix(seen.Keys, keys))
                return false;
            if (keys.Count == seen.Keys.Count || seen.LeftAt == default)
                return true;
            double sailed = Movement.MapKnots(t) * Math.Max(0, (_state.Now - seen.LeftAt).TotalHours);
            // (A quarter over his speed now: he may have been faster before the weather's cap.)
            return seen.LeftNm - LeftNm(t) <= 1.25 * sailed + PassedSlackNm;
        }

        // (Measure) His routes now: a route that is what was left of the one kept keeps its time; any other is new from now.
        private void SeeRoutes(RhythmState r)
        {
            var present = new HashSet<int>();
            foreach (TaskForce t in _state.TaskForces)
            {
                if (!t.AtSea || t.Convoy != null || !_state.IsPlayerSide(t.SideId) || t.Ships.Count == 0 || t.Route.Count == 0)
                    continue;
                present.Add(t.Id);
                List<long> keys = RouteKeys(t);
                if (r.RouteSeen.TryGetValue(t.Id, out SeenRoute seen) && Kept(seen, t, keys))
                {
                    if (seen.Keys.Count != keys.Count)
                    {
                        seen.Keys.Clear();
                        seen.Keys.AddRange(keys);
                    }
                    (seen.LeftNm, seen.LeftAt) = (LeftNm(t), _state.Now);
                    continue;
                }
                var fresh = new SeenRoute { Since = _state.Now, LeftNm = LeftNm(t), LeftAt = _state.Now };
                fresh.Keys.AddRange(keys);
                r.RouteSeen[t.Id] = fresh;
            }
            foreach (int gone in r.RouteSeen.Keys.Where(id => !present.Contains(id)).ToList())
                r.RouteSeen.Remove(gone);
        }

        // (Measure) The ambushes AmbushKeepHours after their end (turned to a chase, or their wait's time out), P5's and P4's submarine records
        // after SubmarineSeamDays.
        // (With an ambush, its warning's key in every side's report book: gone in P7 (package C), as no ambush is
        // reported.)
        // ((Rework P5, A1) A submarine's ambush kept SubmarineSeamDays at least: the seam with P5's surprise submarine reads it (SubmarineAhead).
        // P5's records past their keep dropped (HiddenSubs.Forget).)
        private void Forget(string sideId, RhythmState r)
        {
            List<Ambush> over = r.Ambushes.Where(a => (_state.Now - (a.TurnedAt != default ? a.TurnedAt : a.Until)).TotalHours >= AmbushKeepHours
                                                      && (_state.Now - a.SetAt).TotalHours >= Of(_state).BackHours
                                                      && (!a.Sub || (_state.Now - a.SetAt).TotalDays >= SubmarineSeamDays)).ToList();
            // ((Rework P7, package C) No warning key to take with it any more: an ambush is never reported.)
            foreach (Ambush a in over)
                r.Ambushes.Remove(a);
            foreach (var seam in new[] { r.SubAheadAt, r.HiddenSubAt })
                foreach (int gone in seam.Where(s => (_state.Now - s.Value).TotalDays >= SubmarineSeamDays).Select(s => s.Key).ToList())
                    seam.Remove(gone);
            HiddenSubs.Forget(_state, r);
        }

        // Whether his route has stood since the plan before (RouteSeen).
        internal bool Stood(SideAiState ai, TaskForce his) =>
            ai.Rhythm.RouteSeen.TryGetValue(his.Id, out SeenRoute seen) && seen.Since < _state.Now && Kept(seen, his, RouteKeys(his));

        private readonly Dictionary<int, (DateTime At, GeoPoint From, int Count, List<AheadPoint> Points)> _ahead = new Dictionary<int, (DateTime, GeoPoint, int, List<AheadPoint>)>();

        // (B, common: "His routes are read once a round by one new reader") The points ahead on his route that has stood (Stood), else none; kept
        // for the minute (and his place and route, as a test may move him in it).
        internal List<AheadPoint> Ahead(SideAiState ai, TaskForce his)
        {
            if (his == null || !his.AtSea || his.Route.Count == 0 || !Stood(ai, his))
                return new List<AheadPoint>();
            if (_ahead.TryGetValue(his.Id, out var kept) && kept.At == _state.Now && kept.Count == his.Route.Count && kept.From.Lat == his.Position.Lat && kept.From.Lon == his.Position.Lon)
                return kept.Points;
            List<AheadPoint> points = Walk(his);
            _ahead[his.Id] = (_state.Now, his.Position, his.Route.Count, points);
            return points;
        }

        // His route walked: a point every Cast.ApproachStepNm up to AheadMostNm, and its end (DestinationShortNm short of a port it ends in), his
        // hours to each at his map speed. None stopped.
        internal static List<AheadPoint> Walk(TaskForce his)
        {
            var points = new List<AheadPoint>();
            double knots = Movement.MapKnots(his);
            if (knots <= 0 || his.Route.Count == 0)
                return points;
            var legs = new List<(GeoPoint A, GeoPoint B, double Nm)>(his.Route.Count);
            GeoPoint previous = his.Position;
            double total = 0;
            foreach (RoutePoint p in his.Route)
            {
                double nm = GeoPoint.DistanceNm(previous, p.Point);
                legs.Add((previous, p.Point, nm));
                total += nm;
                previous = p.Point;
            }
            double end = his.DestinationPortId != null ? total - DestinationShortNm : total;
            if (end <= 0)
                return points;
            for (double nm = Cast.ApproachStepNm; nm < end - 1 && nm <= AheadMostNm; nm += Cast.ApproachStepNm)
                points.Add(new AheadPoint(Along(legs, nm), nm, nm / knots, false));
            if (end <= AheadMostNm)
                points.Add(new AheadPoint(Along(legs, end), end, end / knots, true));
            return points;
        }

        private static GeoPoint Along(List<(GeoPoint A, GeoPoint B, double Nm)> legs, double nm)
        {
            foreach (var leg in legs)
            {
                if (nm <= leg.Nm && leg.Nm > 0)
                {
                    double f = nm / leg.Nm;
                    return new GeoPoint(leg.A.Lat + (leg.B.Lat - leg.A.Lat) * f, leg.A.Lon + (leg.B.Lon - leg.A.Lon) * f);
                }
                nm -= leg.Nm;
            }
            return legs[legs.Count - 1].B;
        }

        // (B2) His hours to the place of his route nearest `at` where it passes within `nm` of it (infinite while he is stopped); null: it doesn't.
        internal static double? HoursNear(TaskForce his, GeoPoint at, double nm)
        {
            if (his == null || his.Route.Count == 0)
                return null;
            double knots = Movement.MapKnots(his);
            GeoPoint previous = his.Position;
            double along = 0, best = double.MaxValue, bestAlong = 0;
            foreach (RoutePoint p in his.Route)
            {
                double leg = GeoPoint.DistanceNm(previous, p.Point);
                var (off, t) = Project(at, previous, p.Point);
                if (off < best)
                    (best, bestAlong) = (off, along + t * leg);
                along += leg;
                previous = p.Point;
            }
            if (best > nm)
                return null;
            return knots <= 0 ? double.PositiveInfinity : bestAlong / knots;
        }

        // ((1.0.4 contact rings, S6.1: a boat is met where his sensors find her) His hours until his route first comes within `nm` of `at`: as
        // HoursNear, less the run in from that reach to his nearest pass (none less than now); null: it never comes within it. The timed
        // attack's boat arm (Commander's Approach, ArmsFor, SubArmPoint) with Rhythm.MeetNm.
        internal static double? HoursWithin(TaskForce his, GeoPoint at, double nm)
        {
            if (his == null || his.Route.Count == 0)
                return null;
            double knots = Movement.MapKnots(his);
            GeoPoint previous = his.Position;
            double along = 0, best = double.MaxValue, bestAlong = 0;
            foreach (RoutePoint p in his.Route)
            {
                double leg = GeoPoint.DistanceNm(previous, p.Point);
                var (off, t) = Project(at, previous, p.Point);
                if (off < best)
                    (best, bestAlong) = (off, along + t * leg);
                along += leg;
                previous = p.Point;
            }
            if (best > nm)
                return null;
            if (knots <= 0)
                return double.PositiveInfinity;
            return Math.Max(0, bestAlong - Math.Sqrt(Math.Max(0, nm * nm - best * best))) / knots;
        }

        // The distance (nm) from `p` to the segment a-b and where along it (0-1) the nearest point lies, measured flat round `p` (Cast.SegmentNm's).
        private static (double Nm, double T) Project(GeoPoint p, GeoPoint a, GeoPoint b)
        {
            double k = 60 * Math.Cos(p.Lat * Math.PI / 180);
            double ax = (a.Lon - p.Lon) * k, ay = (a.Lat - p.Lat) * 60, bx = (b.Lon - p.Lon) * k, by = (b.Lat - p.Lat) * 60;
            double dx = bx - ax, dy = by - ay, len = dx * dx + dy * dy;
            double t = len <= 0 ? 0 : Math.Max(0, Math.Min(1, -(ax * dx + ay * dy) / len));
            double x = ax + t * dx, y = ay + t * dy;
            return (Math.Sqrt(x * x + y * y), t);
        }

        // --- The ambush (B1) ----------------------------------------------------------------------------------------------------------

        // The ambush's roll at a send (the Counter share): seeded by the game, the side, his task force, the group or arrival (`by`: "g<id>",
        // "a<id>") and the minute; made at the send, never again for it.
        public static bool AmbushRoll(CampaignState state, string sideId, int hisId, string by, double share) =>
            new Random(GroupTemplates.Seed($"{GroupTemplates.SeedOf(state)}:{sideId}:ambush:{hisId}:{by}:{state.Now:yyyyMMddHHmm}")).NextDouble() < share;

        // ((P9) The `by` of the ambush roll for a free group of the side already at sea, sent at `hisId`:
        // at a group of his command in Career "f" alone (the roll then keyed by his task force and the minute only), since the free group's id
        // comes from the side-wide count (CampaignState.NextId) that every allied delivery moves; else "g<id>" as before (outside Career, at an
        // ally, with Cast.HisOwnNumbering off).
        // ((P9: no chance may change) `n`: this free group's place among the rolls made at that group of
        // his in this plan (Commander.SendToShare counts them in its own order: nearest first, then the side's own order of the groups, which
        // no allied delivery changes), so each free group has its own roll, as each had with its id: "f" for the first (the key as built
        // before), "f<n>" for the next.)
        internal static string FreeAmbushBy(RhythmState r, int hisId, int groupId, int n = 1) =>
            Cast.HisOwnNumbering && MineGroup(r, hisId) ? (n <= 1 || !OwnRollEach ? "f" : $"f{n}") : $"g{groupId}";

        // ((Tests) Off: every free group sent at the same group of his in the same minute shares one ambush roll, and every beaten group first
        // chased by the same group of his in the same minute one rescue roll (the earlier keys), to show their tests fail.)
        internal static bool OwnRollEach = true;

        // Whether the side has made no move at `his` within the Back hours (his slot free): no ambush set at him, at a part of him or at a group
        // holding one of his ships then (a split or a merge gives no fresh slot).
        // ((Rework P6, D6) And no surprise of the side on him today (Surprised), the timed attack's own submarine arm apart (its
        // attack is the day's surprise).)
        internal bool SlotFree(SideAiState ai, TaskForce his) => AmbushAt(ai, his) == null && (!Surprised(_state, ai, his) || AttackOn(ai, his) != null);

        // The side's move at `his` within the Back hours, or null.
        internal Ambush AmbushAt(SideAiState ai, TaskForce his)
        {
            double back = Of(_state).BackHours;
            foreach (Ambush a in ai.Rhythm.Ambushes)
                if ((_state.Now - a.SetAt).TotalHours < back && Falls(a, his))
                    return a;
            return null;
        }

        // Whether a move set at a task force of his falls on `his` now: the same task force, or one holding its lead hull or any of its ships then
        // (a split or a merge gives no fresh slot, nor a fresh seam).
        internal static bool Falls(Ambush a, TaskForce his) =>
            his != null && (a.TaskForceId == his.Id || his.Ships.Any(h => h.Id == a.LeadHullId || a.HullIds.Contains(h.Id)));

        // (B4; Rework P5, A1: "keyed by the lead hull and matched against any of his ships") A surprise submarine of P5's met `his` (by his ships,
        // HiddenSub.Falls) within SubmarineSeamDays: no submarine of P4's ahead of him. (HiddenSubAt, never written, is no longer read.)
        internal bool SubmarineBarred(RhythmState r, TaskForce his)
        {
            if (his == null)
                return false;
            foreach (HiddenSub met in r.HiddenSubs)
                if (met.MetAt != default && (_state.Now - met.MetAt).TotalDays < SubmarineSeamDays && met.Falls(his))
                    return true;
            return false;
        }

        // (B4, for P5; Rework P5, A1) A submarine of P4's set ahead of `his` (its own ambush, matched by his ships as AmbushAt matches) within
        // SubmarineSeamDays; an older save's SubAheadAt by his task force until it runs out.
        public static bool SubmarineAhead(CampaignState state, SideAiState ai, TaskForce his)
        {
            if (his == null)
                return false;
            foreach (Ambush a in ai.Rhythm.Ambushes)
                if (a.Sub && (state.Now - a.SetAt).TotalDays < SubmarineSeamDays && Falls(a, his))
                    return true;
            return ai.Rhythm.SubAheadAt.TryGetValue(his.Id, out DateTime set) && (state.Now - set).TotalDays < SubmarineSeamDays;
        }

        // The wait points ahead of him, nearest first, by every test that holds for any group (see the class); for `group` at sea also those it
        // reaches AmbushLeadHours before him at its map speed, on water for its keel. An arrival's own sea test is WaitArrival's.
        private readonly List<GeoPoint> _hisBases = new List<GeoPoint>();
        private DateTime _hisBasesAt = DateTime.MinValue;

        internal List<AheadPoint> WaitPoints(string sideId, SideAiState ai, TaskForce his, TaskForce group)
        {
            var found = new List<AheadPoint>();
            List<AheadPoint> ahead = Ahead(ai, his);
            if (ahead.Count == 0)
                return found;
            // ((P4) The bases of every side of his, as the rest of P4 reads them (IsPlayerSide). ((Nothing
            // rebuilt per candidate) Found once a minute of the game.))
            if (_hisBasesAt != _state.Now)
            {
                _hisBases.Clear();
                _hisBases.AddRange(_state.Definition.bases.Where(b => _state.OwnerOf(b.id) is string owner && _state.IsPlayerSide(owner)).Select(b => _state.Position(b)));
                _hisBasesAt = _state.Now;
            }
            List<GeoPoint> hisBases = _hisBases;
            GeoPoint? home = his.DestinationPortId is string port && _state.OwnerOf(port) == his.SideId && _state.Base(port) is BaseDefinition b ? _state.Position(b) : (GeoPoint?)null;
            bool sub = group != null && Submarines(group);
            double knots = group == null ? 0 : Movement.MapKnots(group);
            bool carrier = group != null && Carrier(group);
            foreach (AheadPoint p in ahead)
            {
                if (p.Nm < AmbushAheadNm || p.Last && home != null)
                    continue;
                if (group != null && (knots <= 0 || GeoPoint.DistanceNm(group.Position, p.At) / knots + AmbushLeadHours > p.Hours))
                    continue;
                if (_cast.WaterRefusal(p.At, sub) != null || hisBases.Any(h => GeoPoint.DistanceNm(h, p.At) < Cast.ClearNm)
                    || home is GeoPoint end && Cast.SegmentNm(p.At, his.Position, end) < Cast.ClearNm || _cast.Corridor(p.At) != null || !ClearOfHim(p.At, carrier))
                    continue;
                found.Add(p);
            }
            return found;
        }

        private bool Carrier(TaskForce t) => t.Ships.Any(h => CarrierAir.IsCarrier(_catalog, _catalog.Ship(h.UnitIni), h));

        // ((Rework P8, package W4: the enemy prefers to attack under fog or rain that is already there) `waits` (WaitPoints, nearest
        // first) with those where the model has fog or rain at his hour there (StormRules.Covered; within the forecast) put first, each part in
        // its order: the wait taken is the nearest covered one that passes, else the nearest as built. No roll, nothing added or dropped. Calm
        // everywhere, the list as it was.)
        internal List<AheadPoint> CoverFirst(List<AheadPoint> waits)
        {
            if (!StormRules.Enabled || waits == null || waits.Count < 2 || !(_context?.Air?.Weather?.Sample is Func<GeoPoint, DateTime, WeatherSample> sample))
                return waits;
            var covered = new List<AheadPoint>();
            var rest = new List<AheadPoint>();
            foreach (AheadPoint p in waits)
                (p.Hours <= WeatherModel.ForecastHours && StormRules.Covered(sample(p.At, WeatherTimeline.HourOf(_state.Now.AddHours(p.Hours)))) ? covered : rest).Add(p);
            if (covered.Count == 0)
                return waits;
            covered.AddRange(rest);
            return covered;
        }

        // (Common: "a wait or hold point is checked ... against every mover of his at sea: farther from each than the pair's contact range
        // (ContactRanges.ContactNm for the waters there, 120 nm with a carrier) plus 20 nm") Whether `at` is.
        // ((Rework P4, D2) A shadow point at `gate` ShadowSlackNm, `except` the group it shadows.)
        // ((1.0.5, A3: the game master's geometry given a 'whose side' parameter instead of duplicating it) `ours`: an arm of his
        // side's AI commanders (Commander.Converges): "his" movers are then the other sides' (the game master's), each pair's ring with that arm.
        // Null: the game master's, as before.)
        private bool ClearOfHim(GeoPoint at, bool carrier, double gate = WaitGateNm, TaskForce except = null, TaskForce ours = null)
        {
            // ((1.0.4 contact rings) The pair's contact range: the larger of his group's ring and the farthest an AI group of this kind opens one
            // (Far; a carrier's when `carrier`), at their settings (ContactRings.PlanningNm).)
            Geo.NavGrid nav = _context?.Orders?.Nav;
            double waters = nav == null ? 1 : ContactRings.WatersT(nav.CoastDistanceNm(at));
            foreach (TaskForce t in _state.TaskForces)
            {
                if (!t.AtSea || _state.IsPlayerSide(t.SideId) == (ours != null) || t.Ships.Count == 0 || t == except)
                    continue;
                double nm = ContactRings.PlanningNm(_catalog, t, ours, waters, armCarrier: carrier);
                if (GeoPoint.DistanceNm(t.Position, at) <= nm + gate)
                    return false;
            }
            return true;
        }

        // (B1) The arrival `arrival` drawn at `his` waits ahead of him: at the first of `waits` that passes the sea test for its classes, sailing
        // from the nearest supplied port of its side in that sea; a surface group only in the side's own waters. Its At and WaitAt that
        // point, its ambush set. False: none passes, it stays an ordinary arrival and his slot stays free.
        // ((Rework P8, package W4) `cover`: under fog or rain first (CoverFirst); not for a timed attack's submarine arm, whose point is where its
        // surface arms meet him.)
        internal bool WaitArrival(string sideId, SideAiState ai, TaskForce his, Arrival arrival, List<AheadPoint> waits, bool wayOut, bool cover = true)
        {
            bool sub = _cast.KindOf(arrival.Classes) == ContactKind.Submarine;
            foreach (AheadPoint p in cover ? CoverFirst(waits) : waits)
            {
                if (!sub && !_cast.OwnWaters(sideId, _state.Sectors?.SectorAt(p.At)))
                    continue;
                // (Only in its navy's home waters, sailed from its own port where one is near.)
                if (!_cast.AtHome(arrival, p.At))
                    continue;
                if (!(_cast.NearestPortTo(sideId, p.At, arrival) is BaseDefinition from) || _cast.SeaRefusal(p.At, arrival.Classes, from) != null)
                    continue;
                arrival.WaitAt = p.At;
                arrival.At = p.At;
                arrival.PortId = null;
                arrival.FromId = from.id;
                SetAmbush(sideId, ai, his, p, 0, arrival.Id, sub, wayOut);
                return true;
            }
            return false;
        }

        // (B5) His carrier's way out on the share's counter roll with no free submarine to send: an arrival of A1's missile submarine kind (any
        // submarine where none may be drawn) fitted to her gap under her top and the region's, waiting ahead on her route, counted where she is,
        // within K4's limits (EverydayLately). Null: none can be had (nothing is kept then).
        internal Arrival WayOutArrival(string sideId, SideAiState ai, RegionPace pace, HisGroup target)
        {
            if (!(_state.Mover(target.Id) is TaskForce his) || SubmarineBarred(ai.Rhythm, his))
                return null;
            // ((P4: K4 held here too) An everyday arrival like the rest: none when the region
            // has had MostEverydayArrivals this Back period or one was drawn at her already; the record waits out its LastMoveHours then.)
            var (lately, drawnAt, _) = EverydayLately(ai, pace.Region);
            if (lately >= MostEverydayArrivals || drawnAt.Contains(target.Id))
                return null;
            List<AheadPoint> waits = WaitPoints(sideId, ai, his, null);
            if (waits.Count == 0)
                return null;
            // (Rebalance trial: in open ocean one in four, as Everyday.)
            if (!OpenOceanTurn(sideId, ai.Rhythm, pace.Region))
                return null;
            string region = pace.Region == "" ? null : pace.Region;
            double cap = Math.Max(0, Math.Min(pace.Top - pace.Committed, target.Room));
            double gap = Math.Max(1e-3, Math.Min(target.Gap, cap));
            bool Boat(GroupTemplateDefinition t) => !CapitalTemplate(t) && !PatrolTemplate(t) && t.kind == "submarine";
            Arrival arrival = (HasMissileSubmarines(sideId) ? _cast.Decide(sideId, region, ArrivalPurpose.Everyday, "submarine", target.At, allow: t => Boat(t) && MissileSubmarine(t), maxStrength: cap, fit: gap, his: target.Mine) : null)
                              ?? _cast.Decide(sideId, region, ArrivalPurpose.Everyday, "submarine", target.At, allow: Boat, maxStrength: cap, fit: gap, his: target.Mine);
            if (arrival == null)
                return null;
            arrival.TargetId = target.Id;
            if (!WaitArrival(sideId, ai, his, arrival, waits, wayOut: true))
            {
                ai.Arrivals.Remove(arrival);
                return null;
            }
            double strength = _cast.StrengthOf(arrival.Classes);
            pace.Committed += strength;
            target.Committed += strength;
            return arrival;
        }

        // A move of the side set ahead of `his` at `point` (a group at sea `groupId`, or an arrival `arrivalId`), saved (a submarine's is P5's
        // seam: SubmarineAhead); B5's carrier record struck off. ((Rework P7) No warned roll: never warned of.)
        internal Ambush SetAmbush(string sideId, SideAiState ai, TaskForce his, AheadPoint point, int groupId, int arrivalId, bool sub, bool wayOut)
        {
            RhythmState r = ai.Rhythm;
            var ambush = new Ambush
            {
                Id = ++r.AmbushesMade, TaskForceId = his.Id, LeadHullId = his.Ships.Count > 0 ? his.Ships[0].Id : 0, GroupId = groupId, ArrivalId = arrivalId,
                Point = point.At, SetAt = _state.Now, Until = _state.Now.AddHours(point.Hours + AmbushOverHours), Sub = sub, WayOut = wayOut,
                Waiting = groupId != 0 ? _state.Now : default,
            };
            ambush.HullIds.AddRange(his.Ships.Select(h => h.Id));
            r.Ambushes.Add(ambush);
            // ((Rework P6, D6) His day's surprise.)
            Surprise(_state, ai, his);
            if (wayOut && LastMoveOf(_state, r, his) is int key && r.LastMove[key].Kind == HisMoveKind.CarrierStruck)
                r.LastMove.Remove(key);
            return ambush;
        }

        // --- The wait and its end (B2) ------------------------------------------------------------------------------------------------

        // (It becomes a chase) Why a waiting chase stops waiting now (null: it waits on): he entered port, the wait ran out (his
        // time there plus AmbushOverHours), he has no route, his route no longer passes within AmbushTurnNm of the point (he turned, or passed
        // it), or he would be there more than AmbushSlipHours later than reckoned when it was set (he slowed or hove to).
        internal static string WaitEnds(CampaignState state, InterceptTask chase, TaskForce his)
        {
            if (!(chase.WaitAt is GeoPoint wait))
                return null;
            if (his == null || !his.AtSea)
                return "he entered port";
            if (state.Now >= chase.WaitUntil)
                return "the wait ran out";
            if (his.Route.Count == 0)
                return "he has no route";
            if (!(HoursNear(his, wait, AmbushTurnNm) is double hours))
                return "he turned";
            if ((state.Now.AddHours(Math.Min(hours, 1e5)) - chase.WaitUntil.AddHours(-AmbushOverHours)).TotalHours > AmbushSlipHours)
                return "he slowed";
            return null;
        }

        // The side's ambush whose group is `groupId` (waiting or set at sea), not ended; null.
        internal static Ambush AmbushOfGroup(SideAiState ai, int groupId) => ai.Rhythm.Ambushes.LastOrDefault(a => a.GroupId == groupId && a.TurnedAt == default);

        // The side's ambush made for arrival `arrivalId`; null.
        internal static Ambush AmbushOfArrival(SideAiState ai, int arrivalId) => ai.Rhythm.Ambushes.LastOrDefault(a => a.ArrivalId == arrivalId && arrivalId != 0);

        // Its end kept (P7 reads it): when and why.
        internal static void Turned(Ambush ambush, DateTime now, string why)
        {
            if (ambush == null || ambush.TurnedAt != default)
                return;
            ambush.TurnedAt = now;
            ambush.Why = why;
        }
    }

    // (Rework P4, B) His route as the rhythm last saw it (RhythmState.RouteSeen): what was left of it (Rhythm.RouteKeys) and the plan it was
    // first seen at. ((P4) How long what was left of it was, and when: Rhythm.Kept; nothing in an older save.)
    internal sealed class SeenRoute
    {
        public readonly List<long> Keys = new List<long>();
        public DateTime Since, LeftAt;
        public double LeftNm;
    }

    // (Rework P4, B1-B5) One move of the side ahead of a task force of his (RhythmState.Ambushes): its number, his task force and its lead hull
    // and ships then (his slot: a split or merge gives none fresh), the group set waiting (0 until an arrival's group is placed) or the arrival
    // drawn for it, the point, when set, until when it waits (his reckoned time there plus Rhythm.AmbushOverHours), a submarine's, B5's
    // way out, since when its group waits there (default until it does), when and why it turned to a chase. Kept Rhythm.AmbushKeepHours after
    // its end. ((Rework P7) Its warned flag is gone with its roll; an older save's "Warned" is ignored at load.)
    internal sealed class Ambush
    {
        public int Id, TaskForceId, LeadHullId, GroupId, ArrivalId;
        public readonly List<int> HullIds = new List<int>();
        public GeoPoint Point;
        public DateTime SetAt, Until, Waiting, TurnedAt;
        public bool Sub, WayOut;
        public string Why;
    }
}
