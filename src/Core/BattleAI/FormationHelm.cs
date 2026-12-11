using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (0.25, Battle AI overhaul, package L1: pathfinding to steer the formation) What the helm is
    // asked to sail: the points of a way (the commander's, a long one on the campaign's grid, a loop), the one of them it goes for straight
    // from where it is (DirectTo: the battle's grid finds its own way there, the coarse points before it dropped), the rest leg by leg.
    internal sealed class HelmGoal
    {
        public readonly List<GeoPoint> Way = new List<GeoPoint>();
        public int DirectTo = -1;
        public bool Submarine;

        public int Need => Submarine ? NavGrid.SubmarineDepthM : NavGrid.OpenWaterDepthM;

        public static HelmGoal To(GeoPoint point, bool submarine = false) => Along(new[] { point }, 0, submarine);

        public static HelmGoal Along(IEnumerable<GeoPoint> way, int directTo, bool submarine = false)
        {
            var goal = new HelmGoal { Submarine = submarine };
            goal.Way.AddRange(way);
            goal.DirectTo = Math.Min(directTo, goal.Way.Count - 1);
            return goal;
        }

        // ((For package L2's landings) An approach to `start`, then round `loop` `laps` times (a landing's racetrack off its beach).)
        public static HelmGoal Racetrack(GeoPoint start, IReadOnlyList<GeoPoint> loop, int laps)
        {
            var goal = new HelmGoal { DirectTo = 0 };
            goal.Way.Add(start);
            for (int i = 0; i < laps; i++)
                goal.Way.AddRange(loop);
            return goal;
        }
    }

    // The helm's way: its points (null: none at any width), the width it was planned for and the narrowest a leg of it needed.
    internal sealed class HelmRoute
    {
        public List<GeoPoint> Way;
        public double FullNm, Nm;
        // Legs looked at, those the A* routed (not straight), the pixels it searched; a leg with no way at any width (the way cut there).
        public int Legs, Searches, Searched;
        public bool Blocked;
        // A point it went for moved to clear water (it lay in shallows or too near them).
        public bool Moved;

        public bool Narrow => Way != null && Nm < FullNm - 1e-6;
    }

    // What an order asks of the helm (FormationHelm.Of): a way, a course looked along, a station off its leader, or nothing.
    internal enum HelmKind { None, Way, Course, Station }

    internal sealed class HelmAsk
    {
        public HelmKind Kind;
        public HelmGoal Goal;
        public double CourseDeg, StationNm;
    }

    // The legs searched, by the battle grid's version, the water, the width and both ends' pixels; any thread (one lock). Kept to
    // MostKept, then forgotten all at once (a battle rarely asks that many).
    internal sealed class HelmCache
    {
        public const int MostKept = 2048;
        private readonly Dictionary<(int, int, int, long, long), List<GeoPoint>> _legs = new Dictionary<(int, int, int, long, long), List<GeoPoint>>();
        public int Hits { get; private set; }

        private static (int, int, int, long, long) Key(BattleGrid grid, int need, double nm, GeoPoint a, GeoPoint b) =>
            (grid.Version, need, (int)Math.Round(nm * 100), BattleGrid.Key(Seabed.PixelX(a.Lon), Seabed.PixelY(a.Lat)), BattleGrid.Key(Seabed.PixelX(b.Lon), Seabed.PixelY(b.Lat)));

        // A leg known: its points, `b` itself last; null: not known.
        public List<GeoPoint> Find(BattleGrid grid, int need, double nm, GeoPoint a, GeoPoint b)
        {
            lock (_legs)
            {
                if (!_legs.TryGetValue(Key(grid, need, nm, a, b), out List<GeoPoint> leg))
                    return null;
                Hits++;
                var copy = new List<GeoPoint>(leg);
                copy[copy.Count - 1] = b;
                return copy;
            }
        }

        public void Keep(BattleGrid grid, int need, double nm, GeoPoint a, GeoPoint b, List<GeoPoint> leg)
        {
            lock (_legs)
            {
                if (_legs.Count >= MostKept)
                    _legs.Clear();
                _legs[Key(grid, need, nm, a, b)] = new List<GeoPoint>(leg);
            }
        }

        public int Count
        {
            get { lock (_legs) return _legs.Count; }
        }
    }

    // (0.25, Battle AI overhaul, package L1) The battle AI's helm: the one service its movement orders go through (Game/Battle/
    // BattleSession.Helm), on the battle's grid (BattleGrid, GridRouter), for a formation `r` round its leader (RadiusNm of its stations
    // and StationMarginNm, LoneNm to MostNm: BattleOrders.ClearOf's room):
    // - a way (Plan): the point it goes for straight (HelmGoal.DirectTo) routed from where the leader is, the rest leg by leg; a leg clear
    //   straight at `r` kept, else the A* at `r`, then r/2, then LoneNm (Widths); a point in shallows or too near them moved to the
    //   nearest clear water within GoalSnapNm; a leg that leaves the window cut at its edge and the rest kept as it is (the campaign's
    //   ways, SeaWays, beyond: the window slides as the group nears its edge, and the helm plans again). The narrowest width a leg
    //   needed is the route's (HelmRoute.Nm): narrower than the formation's, its stations are drawn in (Narrowed). `quick`: only legs
    //   straight or in the cache (HelmCache), else nothing: the caller searches off the main thread;
    // - a course (CourseOrder, a defensive turn, a course held): looked along for AheadNm at its speed at `r` (BlockedNm); a clear one
    //   near it (ClearCourse);
    // - a station off the leader (a decoy picket, a threat-axis station): as far out along its bearing as the water lets it (RayNm);
    // - a formation drawn in for narrow water (Narrowed): each station in the same proportion to fit, a column astern of the leader when
    //   that would put two ships within ShipsApartNm; back as it was once the water ahead is open again (OpenAgain);
    // - a leader's scripted way watched (CrossesShallows: the first of its next legs that crosses shallows for a lone ship).
    internal static class FormationHelm
    {
        public const double LoneNm = BattleOrders.LoneClearNm, MarginNm = BattleOrders.StationMarginNm, MostNm = BattleOrders.ClearMostNm;
        public const double GoalSnapNm = 3, EdgeNm = 1, LookAheadMinutes = 10, LookAheadLeastNm = 2, CourseStepDeg = 15;
        public const double ColumnSpacingNm = 0.5, ShipsApartNm = 0.35, StationRoomNm = 0.25, RestoreAheadNm = 10;
        // How many legs of a scripted way are watched ahead.
        public const int WatchedLegs = 3;

        // The room a formation needs round its leader: its widest station and the margin, LoneNm to MostNm.
        public static double ROf(double radiusNm) => Math.Max(LoneNm, Math.Min(MostNm, radiusNm + MarginNm));

        // Its widest station (0: none).
        public static double RadiusNm(IEnumerable<(double Right, double Ahead)> stations) =>
            stations.Select(s => Math.Sqrt(s.Right * s.Right + s.Ahead * s.Ahead)).DefaultIfEmpty(0).Max();

        // The widths a leg is tried at, widest first: `r`, r/2, LoneNm (none under LoneNm, none twice).
        public static List<double> Widths(double r)
        {
            var widths = new List<double> { Math.Max(LoneNm, r) };
            foreach (double w in new[] { r / 2, LoneNm })
                if (w >= LoneNm - 1e-9 && w < widths[widths.Count - 1] - 1e-6)
                    widths.Add(w);
            return widths;
        }

        // How far it looks ahead on a course at `knots`.
        public static double AheadNm(double knots) => Math.Max(LookAheadLeastNm, knots * LookAheadMinutes / 60);

        // --- Ways ------------------------------------------------------------------------------------------------------------------

        // The way for `goal` from `from` (see the header); null when `quick` and a leg would need a search.
        public static HelmRoute Plan(BattleGrid grid, GeoPoint from, HelmGoal goal, double r, HelmCache cache = null, bool quick = false)
        {
            var route = new HelmRoute { FullNm = Math.Max(LoneNm, r), Nm = Math.Max(LoneNm, r), Way = new List<GeoPoint>() };
            List<GeoPoint> points = goal.Way;
            int need = goal.Need, i = 0;
            GeoPoint at = from;
            bool Leg(GeoPoint a, GeoPoint b, out bool searchNeeded)
            {
                searchNeeded = false;
                route.Legs++;
                foreach (double w in Widths(r))
                {
                    GeoPoint target = b;
                    if (grid.Local(b, out int bc, out int br) && grid.Room(bc, br, BattleGrid.NeedIndex(need)) <= w)
                    {
                        if (!(GridRouter.ClearNear(grid, b, need, w, GoalSnapNm) is GeoPoint near))
                            continue;
                        target = near;
                    }
                    Func<int, int, bool> passable = GridRouter.Passable(grid, a, need, w);
                    List<GeoPoint> leg = GridRouter.Line(grid, a, target, passable) ? new List<GeoPoint> { target } : cache?.Find(grid, need, w, a, target);
                    if (leg == null)
                    {
                        if (quick)
                        {
                            searchNeeded = true;
                            return false;
                        }
                        leg = GridRouter.Path(grid, a, target, passable, out int searched);
                        route.Searches++;
                        route.Searched += searched;
                        if (leg != null)
                            cache?.Keep(grid, need, w, a, target, leg);
                    }
                    if (leg == null)
                        continue;
                    route.Nm = Math.Min(route.Nm, w);
                    route.Moved |= GeoPoint.DistanceNm(target, b) > 0.01;
                    route.Way.AddRange(leg);
                    at = target;
                    return true;
                }
                return false;
            }
            bool Fails(GeoPoint a, GeoPoint b)
            {
                if (Leg(a, b, out bool search))
                    return false;
                if (!search)
                    route.Blocked = true;
                return true;
            }
            if (points.Count == 0)
                return route;
            // (The point it goes for straight: the farthest of the head within the window.)
            if (goal.DirectTo >= 0)
            {
                int k = goal.DirectTo;
                while (k >= 0 && !grid.Covers(points[k], EdgeNm))
                    k--;
                if (k >= 0 && grid.Covers(from, 0))
                {
                    if (Fails(from, points[k]))
                        return Cut(route, quick);
                    i = k + 1;
                }
            }
            for (; i < points.Count; i++)
            {
                GeoPoint b = points[i];
                if (!grid.Covers(at, 0))
                {
                    route.Way.AddRange(points.Skip(i));
                    break;
                }
                if (!grid.Covers(b, EdgeNm))
                {
                    // (The leg leaves the window: routed to its last point inside, on as it is from there.)
                    GeoPoint edge = EdgeOf(grid, at, b);
                    if (GeoPoint.DistanceNm(at, edge) > GridRouter.StepNm && Fails(at, edge))
                        return Cut(route, quick);
                    route.Way.AddRange(points.Skip(i));
                    break;
                }
                if (Fails(at, b))
                    return Cut(route, quick);
            }
            return route;
        }

        // A route that failed at a leg: null when quick (a search is needed) or nothing was routed; else cut there.
        private static HelmRoute Cut(HelmRoute route, bool quick)
        {
            if (quick && !route.Blocked)
                return null;
            if (route.Way.Count == 0)
                route.Way = null;
            return route;
        }

        // The last point of the leg from `a` toward `b` still EdgeNm inside the window.
        private static GeoPoint EdgeOf(BattleGrid grid, GeoPoint a, GeoPoint b)
        {
            double nm = GeoPoint.DistanceNm(a, b), course = GeoPoint.BearingDeg(a, b);
            GeoPoint last = a;
            for (double d = 1; d < nm; d += 1)
            {
                GeoPoint p = GeoPoint.Offset(a, course, d);
                if (!grid.Covers(p, EdgeNm + 1))
                    break;
                last = p;
            }
            return last;
        }

        // The points of `way` still ahead of a leader at `at`: from the leg it is nearest on (its end first).
        public static List<GeoPoint> Remaining(IReadOnlyList<GeoPoint> way, GeoPoint at)
        {
            if (way == null || way.Count == 0)
                return new List<GeoPoint>();
            int best = 0;
            double nearest = double.MaxValue;
            for (int i = 1; i < way.Count; i++)
            {
                double nm = SegmentNm(at, way[i - 1], way[i], out double t);
                if (nm < nearest - 1e-9)
                {
                    nearest = nm;
                    // (Short of the leg's start: that point is still ahead.)
                    best = t <= 0 ? i - 1 : i;
                }
            }
            return way.Skip(best).ToList();
        }

        // How far `p` is from the segment a-b (flat, at its latitude), and where along it (0 to 1) the nearest point is.
        private static double SegmentNm(GeoPoint p, GeoPoint a, GeoPoint b, out double t)
        {
            double k = Math.Cos(p.Lat * Math.PI / 180);
            double ax = GeoPoint.Lon180(a.Lon - p.Lon) * 60 * k, ay = (a.Lat - p.Lat) * 60, bx = GeoPoint.Lon180(b.Lon - p.Lon) * 60 * k, by = (b.Lat - p.Lat) * 60;
            double ex = bx - ax, ey = by - ay, len2 = ex * ex + ey * ey;
            t = len2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, -(ax * ex + ay * ey) / len2));
            double x = ax + t * ex, y = ay + t * ey;
            return Math.Sqrt(x * x + y * y);
        }

        // The first of the next WatchedLegs legs from `at` along `next` that crosses water a lone ship can't sail (LoneNm round, `need`
        // deep) within the window; -1: none.
        public static int CrossesShallows(BattleGrid grid, GeoPoint at, IReadOnlyList<GeoPoint> next, int need = NavGrid.OpenWaterDepthM)
        {
            GeoPoint a = at;
            for (int i = 0; i < next.Count && i < WatchedLegs; i++)
            {
                if (!grid.Covers(a, 0))
                    return -1;
                GeoPoint b = next[i];
                if (!GridRouter.Line(grid, a, b, GridRouter.Passable(grid, a, need, LoneNm), outside: true))
                    return i;
                a = b;
            }
            return -1;
        }

        // --- Courses ---------------------------------------------------------------------------------------------------------------

        // How far along `course` from `at` the water first isn't `r` clear, `nm` at most; null: clear (or out of the window from there).
        public static double? BlockedNm(BattleGrid grid, GeoPoint at, double course, double nm, int need, double r)
        {
            Func<int, int, bool> passable = GridRouter.Passable(grid, at, need, r);
            int steps = Math.Max(1, (int)Math.Ceiling(nm / GridRouter.StepNm));
            for (int i = 1; i <= steps; i++)
            {
                double d = nm * i / steps;
                if (!grid.Local(GeoPoint.Offset(at, course, d), out int c, out int row))
                    return null;
                if (!passable(c, row))
                    return d;
            }
            return null;
        }

        // The course nearest `course`, CourseStepDeg at a time either side up to `maxOffDeg`, clear for `nm` at `r` (then LoneNm); null: none.
        public static double? ClearCourse(BattleGrid grid, GeoPoint at, double course, double nm, int need, double r, double maxOffDeg)
        {
            foreach (double w in r > LoneNm + 1e-6 ? new[] { r, LoneNm } : new[] { LoneNm })
                for (double off = 0; off <= maxOffDeg + 1e-9; off += CourseStepDeg)
                    foreach (double turned in off == 0 ? new[] { course } : new[] { course + off, course - off })
                        if (BlockedNm(grid, at, turned, nm, need, w) == null)
                            return (turned % 360 + 360) % 360;
            return null;
        }

        // How far out along `bearing` from `from` the water is `need` deep with `room` round it, `nm` at most (a station's reach).
        public static double RayNm(BattleGrid grid, GeoPoint from, double bearing, double nm, int need, double room = StationRoomNm)
        {
            int n = BattleGrid.NeedIndex(need);
            int steps = Math.Max(1, (int)Math.Ceiling(nm / GridRouter.StepNm));
            double clear = 0;
            for (int i = 1; i <= steps; i++)
            {
                double d = nm * i / steps;
                if (grid.Local(GeoPoint.Offset(from, bearing, d), out int c, out int row) && grid.Room(c, row, n) <= room)
                    return clear;
                clear = d;
            }
            return nm;
        }

        // --- Stations --------------------------------------------------------------------------------------------------------------

        // A formation's stations (right and ahead of its leader, nm) fit to `radiusNm`: each drawn in in the same proportion (left as they
        // are when they fit); a column astern of the leader, ColumnSpacingNm apart in the order they were ahead, when drawing in would put
        // two ships (the leader too) within ShipsApartNm.
        public static List<(double Right, double Ahead)> Narrowed(IReadOnlyList<(double Right, double Ahead)> stations, double radiusNm, out bool column)
        {
            column = false;
            double widest = RadiusNm(stations);
            if (widest <= radiusNm + 1e-6)
                return stations.ToList();
            double share = Math.Max(0, radiusNm) / widest;
            List<(double Right, double Ahead)> drawn = stations.Select(s => (s.Right * share, s.Ahead * share)).ToList();
            var all = new[] { (Right: 0.0, Ahead: 0.0) }.Concat(drawn).ToList();
            bool tooNear = false;
            for (int i = 0; i < all.Count && !tooNear; i++)
                for (int j = i + 1; j < all.Count; j++)
                {
                    double dr = all[i].Right - all[j].Right, da = all[i].Ahead - all[j].Ahead;
                    if (dr * dr + da * da < ShipsApartNm * ShipsApartNm)
                    {
                        tooNear = true;
                        break;
                    }
                }
            if (!tooNear)
                return drawn;
            column = true;
            var order = Enumerable.Range(0, stations.Count).OrderByDescending(i => stations[i].Ahead).ThenBy(i => i).ToList();
            var line = new (double Right, double Ahead)[stations.Count];
            for (int k = 0; k < order.Count; k++)
                line[order[k]] = (0, -(k + 1) * ColumnSpacingNm);
            return line.ToList();
        }

        // The least room (BattleGrid.Room, `need` deep) along the next RestoreAheadNm of a leader's way from `at` through `ahead` (none:
        // straight on along `headingDeg`), every StepNm; RoomCapNm where it leaves the window. What a formation's stations must fit in
        // before it gets there.
        public static double RoomAhead(BattleGrid grid, GeoPoint at, IReadOnlyList<GeoPoint> ahead, double headingDeg, int need)
        {
            double room = grid.RoomAt(at, need), left = RestoreAheadNm;
            var points = ahead != null && ahead.Count > 0 ? ahead.ToList() : new List<GeoPoint> { GeoPoint.Offset(at, headingDeg, RestoreAheadNm) };
            GeoPoint a = at;
            foreach (GeoPoint p in points)
            {
                double nm = Math.Min(left, GeoPoint.DistanceNm(a, p)), course = GeoPoint.BearingDeg(a, p);
                for (double d = GridRouter.StepNm; d <= nm + 1e-9; d += GridRouter.StepNm)
                    room = Math.Min(room, grid.RoomAt(GeoPoint.Offset(a, course, d), need));
                left -= nm;
                if (left <= 1e-9)
                    break;
                a = p;
            }
            return room;
        }

        // Open water again for a formation drawn in: room for its own width (`fullR`) where its leader is and along the next RestoreAheadNm
        // of its way.
        public static bool OpenAgain(BattleGrid grid, GeoPoint at, IReadOnlyList<GeoPoint> ahead, int need, double fullR)
        {
            if (grid.RoomAt(at, need) <= fullR)
                return false;
            GeoPoint a = at;
            double left = RestoreAheadNm;
            foreach (GeoPoint p in ahead)
            {
                double nm = GeoPoint.DistanceNm(a, p);
                GeoPoint b = nm > left ? GeoPoint.Offset(a, GeoPoint.BearingDeg(a, p), left) : p;
                if (!GridRouter.Line(grid, a, b, GridRouter.Passable(grid, a, need, fullR), outside: true))
                    return false;
                left -= Math.Min(nm, left);
                if (left <= 0)
                    break;
                a = b;
            }
            return true;
        }

        // --- The orders --------------------------------------------------------------------------------------------------------------

        // What `order` asks of the helm: every movement order of the battle AI's is one (see the header).
        public static HelmAsk Of(CommandOrder order)
        {
            HelmAsk Way(List<GeoPoint> way, int directTo, bool submarine = false) =>
                way == null || way.Count == 0 ? new HelmAsk() : new HelmAsk { Kind = HelmKind.Way, Goal = HelmGoal.Along(way, directTo, submarine) };
            switch (order)
            {
                case MoveOrder move:
                    return Way(move.Way ?? new List<GeoPoint> { move.To }, int.MaxValue);
                case WithdrawOrder withdraw:
                    return Way(withdraw.Way, int.MaxValue);
                case ReturnOrder back:
                    return Way(back.Way, HoldIndex(back.Way, back.HoldsAt.HasValue ? back.Loop.Count : 0));
                case DetachOrder detach:
                    return Way(detach.Way, int.MaxValue);
                case SubOrder sub when sub.Moves:
                    return Way(sub.Way, sub.Hold ? -1 : sub.Return ? HoldIndex(sub.Way, sub.HoldsAt.HasValue ? sub.Loop.Count : 0) : int.MaxValue, submarine: true);
                case CourseOrder course:
                    return new HelmAsk { Kind = HelmKind.Course, CourseDeg = course.CourseDeg };
                case DefensiveTurnOrder turn when !turn.Release:
                    return new HelmAsk { Kind = HelmKind.Course, CourseDeg = turn.CourseDeg };
                case DecoyOrder decoy when decoy.Active:
                    return new HelmAsk { Kind = HelmKind.Station, CourseDeg = decoy.BearingDeg, StationNm = decoy.Nm };
                case StationOrder stations when !stations.Release:
                    return new HelmAsk { Kind = HelmKind.Station };
                default:
                    return new HelmAsk();
            }
        }

        // A way back to a hold and round its loop (BattleRoutes, SubCommander's Return): the hold's index (the end of the way there),
        // routed straight; -1: no way there (on it already), the loop leg by leg.
        private static int HoldIndex(List<GeoPoint> way, int loopCount)
        {
            if (way == null || loopCount == 0)
                return int.MaxValue;
            int looped = loopCount == 1 ? 1 : BattleRoutes.Laps * loopCount;
            return way.Count - looped - 1;
        }
    }
}
