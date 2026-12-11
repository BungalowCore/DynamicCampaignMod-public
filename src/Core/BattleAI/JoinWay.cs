using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.BattleAI
{
    // (Allied battle AI, package 3: Join me with two of his groups in company) The way
    // of an allied group asked to join the player round all of his formation, not one circle at a time. His surface groups are circles
    // (AllyRequests.KeepOut: round each leader, his spread and JoinClearNm). In a flat frame round the group (a battle's distances):
    // 1. circles that overlap or come within twice JoinPassNm of each other are one obstacle; each obstacle is the convex hull of its
    //    circles, each circle taken as a 24-sided polygon round it JoinPassNm out (its sides JoinPassNm outside the circle, never
    //    inside), and obstacles whose hulls meet are one again, until none do;
    // 2. the way is the shortest walk from the group to the goal over the hulls' corners (a visibility walk: a leg may touch a hull,
    //    never cross its inside, and is checked against EVERY obstacle); of two ways of near the same length, the one whose first leg
    //    goes to the group's own side of her course (SideOf, from her circle: the first of KeepOut) is taken: OwnSideNm on the other;
    // 3. a leg from a group already inside a hull (between two of his groups, never inside a circle) or to a goal inside one is checked
    //    against that hull's circles alone, so that it can leave or reach the gap;
    // 4. a group inside a circle leaves by the nearest point clear of every circle (ClearNear, JoinPassNm out);
    // 5. a goal inside a circle (a station no push could clear: AllyRequests.Station) is never sailed for: the group holds at the
    //    nearest point clear of every circle to it (Blocked: told once in the log), so that it never circles for ever;
    // 6. no way found at all: it holds where it is (Blocked and NoWay: told in the log in words of its own).
    // (The straight leg is no exception: it is tested as every other leg (2.), against the hulls (JoinPassNm outside
    // each circle, a merged obstacle's gaps closed), so that a group running faster than it was read never cuts inside the circles.)
    // Its next point (Next: the goal itself when the straight leg is clear) is led along her course by the caller (BattleCommander.Keep).
    internal readonly struct JoinLeg
    {
        public readonly GeoPoint Next, Goal;
        public readonly bool Round, Blocked, NoWay;

        public JoinLeg(GeoPoint next, GeoPoint goal, bool round, bool blocked, bool noWay = false)
        {
            Next = next;
            Goal = goal;
            Round = round;
            Blocked = blocked;
            NoWay = noWay;
        }
    }

    internal static class JoinWay
    {
        // The sides of a circle's polygon; the extra length the way to the other side of her course may cost before it is taken; the
        // steps of the search for the nearest clear point (nm, and directions).
        public const int Sides = 24;
        public const double OwnSideNm = 0.25, ClearStepNm = 0.5, ClearMostNm = 60, ClearDirections = 36;

        private readonly struct P
        {
            public readonly double X, Y;

            public P(double x, double y)
            {
                X = x;
                Y = y;
            }

            public static P operator -(P a, P b) => new P(a.X - b.X, a.Y - b.Y);
            public static P operator +(P a, P b) => new P(a.X + b.X, a.Y + b.Y);
            public static P operator *(P a, double k) => new P(a.X * k, a.Y * k);
            public double Length => Math.Sqrt(X * X + Y * Y);
        }

        private sealed class Obstacle
        {
            public readonly List<int> Circles = new List<int>();
            public List<P> Hull;
        }

        public static JoinLeg Way(GeoPoint from, GeoPoint goal, IReadOnlyList<(GeoPoint Centre, double RadiusNm)> keepOut, double headingDeg)
        {
            if (keepOut == null || keepOut.Count == 0)
                return new JoinLeg(goal, goal, false, false);
            P Local(GeoPoint g)
            {
                double d = GeoPoint.DistanceNm(from, g);
                if (d < 1e-9)
                    return new P(0, 0);
                double b = GeoPoint.BearingDeg(from, g) * Math.PI / 180;
                return new P(d * Math.Sin(b), d * Math.Cos(b));
            }
            GeoPoint Geo(P p) => p.Length < 1e-9 ? from : GeoPoint.Offset(from, Math.Atan2(p.X, p.Y) * 180 / Math.PI, p.Length);
            var centres = keepOut.Select(k => Local(k.Centre)).ToList();
            var radii = keepOut.Select(k => k.RadiusNm).ToList();
            bool InCircle(P p, double margin = 0) => Enumerable.Range(0, centres.Count).Any(i => (p - centres[i]).Length < radii[i] + margin - 1e-6);
            P start = new P(0, 0), end = Local(goal);
            bool blocked = false;
            // 5. A goal inside a circle: the nearest clear point to it.
            if (InCircle(end))
            {
                blocked = true;
                end = ClearNear(end, start, InCircle);
            }
            GeoPoint target = Geo(end);
            // 4. Inside a circle: out by the nearest clear point.
            if (InCircle(start))
                return new JoinLeg(Geo(ClearNear(start, end, InCircle)), target, true, blocked);
            List<Obstacle> obstacles = Obstacles(centres, radii);
            bool Free(P a, P b)
            {
                foreach (Obstacle o in obstacles)
                {
                    // 3. An end inside a hull (a gap between his groups): that hull's circles alone.
                    if (Inside(o.Hull, a) || Inside(o.Hull, b))
                    {
                        if (o.Circles.Any(i => SegmentNear(a, b, centres[i], radii[i])))
                            return false;
                    }
                    else if (CrossesInside(o.Hull, a, b))
                        return false;
                }
                return true;
            }
            // (The straight leg clear by the same test as every other leg: straight.)
            if (Free(start, end))
                return new JoinLeg(target, target, false, blocked);
            // 2. The visibility walk: the group, the goal and every hull corner.
            var nodes = new List<P> { start, end };
            nodes.AddRange(obstacles.SelectMany(o => o.Hull));
            P reference = centres[0];
            double ownSide = SideOf(reference, start, headingDeg);
            int n = nodes.Count;
            var cost = Enumerable.Repeat(double.PositiveInfinity, n).ToArray();
            var previous = Enumerable.Repeat(-1, n).ToArray();
            var done = new bool[n];
            cost[0] = 0;
            for (int round = 0; round < n; round++)
            {
                int u = -1;
                for (int i = 0; i < n; i++)
                    if (!done[i] && (u < 0 || cost[i] < cost[u]))
                        u = i;
                if (u < 0 || double.IsPositiveInfinity(cost[u]) || u == 1)
                    break;
                done[u] = true;
                for (int v = 0; v < n; v++)
                {
                    if (done[v] || v == u)
                        continue;
                    double c = cost[u] + (nodes[v] - nodes[u]).Length + (u == 0 && v != 1 && SideOf(reference, nodes[v], headingDeg) != ownSide ? OwnSideNm : 0);
                    if (c < cost[v] - 1e-9 && Free(nodes[u], nodes[v]))
                    {
                        cost[v] = c;
                        previous[v] = u;
                    }
                }
            }
            // 6. No way: it holds where it is.
            if (previous[1] < 0)
                return new JoinLeg(from, target, true, true, noWay: true);
            int next = 1;
            while (previous[next] != 0)
                next = previous[next];
            return new JoinLeg(Geo(nodes[next]), target, next != 1, blocked);
        }

        // 1. The obstacles: circles that overlap or come within twice JoinPassNm, then hulls that meet, merged.
        private static List<Obstacle> Obstacles(List<P> centres, List<double> radii)
        {
            int count = centres.Count;
            var group = Enumerable.Range(0, count).ToArray();
            int Find(int i) => group[i] == i ? i : group[i] = Find(group[i]);
            for (int i = 0; i < count; i++)
                for (int j = i + 1; j < count; j++)
                    if ((centres[i] - centres[j]).Length <= radii[i] + radii[j] + 2 * AllyRequests.JoinPassNm)
                        group[Find(i)] = Find(j);
            while (true)
            {
                List<Obstacle> obstacles = Enumerable.Range(0, count).GroupBy(Find).Select(g =>
                {
                    var o = new Obstacle();
                    o.Circles.AddRange(g);
                    o.Hull = Hull(o.Circles.SelectMany(i => Polygon(centres[i], radii[i])).ToList());
                    return o;
                }).ToList();
                bool merged = false;
                for (int a = 0; a < obstacles.Count && !merged; a++)
                    for (int b = a + 1; b < obstacles.Count && !merged; b++)
                        if (Meet(obstacles[a].Hull, obstacles[b].Hull))
                        {
                            group[Find(obstacles[a].Circles[0])] = Find(obstacles[b].Circles[0]);
                            merged = true;
                        }
                if (!merged)
                    return obstacles;
            }
        }

        // A circle as the polygon its hull is made of: Sides corners, each side JoinPassNm outside the circle.
        private static IEnumerable<P> Polygon(P c, double r)
        {
            double out_ = (r + AllyRequests.JoinPassNm) / Math.Cos(Math.PI / Sides);
            for (int k = 0; k < Sides; k++)
            {
                double a = 2 * Math.PI * k / Sides;
                yield return new P(c.X + out_ * Math.Sin(a), c.Y + out_ * Math.Cos(a));
            }
        }

        private static double Cross(P o, P a, P b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        // The convex hull, counter-clockwise (Andrew's monotone chain).
        private static List<P> Hull(List<P> points)
        {
            List<P> sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
            if (sorted.Count < 3)
                return sorted;
            var hull = new List<P>();
            foreach (P p in sorted)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 1e-12)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            int lower = hull.Count + 1;
            for (int i = sorted.Count - 2; i >= 0; i--)
            {
                P p = sorted[i];
                while (hull.Count >= lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 1e-12)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        // Strictly inside a counter-clockwise convex polygon (its edge not inside).
        private static bool Inside(List<P> hull, P p)
        {
            for (int i = 0; i < hull.Count; i++)
                if (Cross(hull[i], hull[(i + 1) % hull.Count], p) <= 1e-6)
                    return false;
            return true;
        }

        // Whether the leg a-b crosses the polygon's inside (touching its edge or a corner does not): Cyrus-Beck clipping.
        private static bool CrossesInside(List<P> hull, P a, P b)
        {
            P d = b - a;
            double enter = 0, leave = 1;
            for (int i = 0; i < hull.Count; i++)
            {
                P e0 = hull[i], e1 = hull[(i + 1) % hull.Count];
                // (Outward normal of a counter-clockwise edge.)
                var normal = new P(e1.Y - e0.Y, -(e1.X - e0.X));
                double num = normal.X * (e0.X - a.X) + normal.Y * (e0.Y - a.Y), den = normal.X * d.X + normal.Y * d.Y;
                if (Math.Abs(den) < 1e-12)
                {
                    if (num <= 1e-7)
                        return false;
                    continue;
                }
                double t = num / den;
                if (den > 0)
                    leave = Math.Min(leave, t);
                else
                    enter = Math.Max(enter, t);
                if (enter >= leave)
                    return false;
            }
            return (leave - enter) * d.Length > 1e-4;
        }

        // Whether two convex polygons meet (a corner of either inside the other, or two edges crossing).
        private static bool Meet(List<P> a, List<P> b)
        {
            if (a.Any(p => Inside(b, p)) || b.Any(p => Inside(a, p)))
                return true;
            for (int i = 0; i < a.Count; i++)
                for (int j = 0; j < b.Count; j++)
                    if (Intersect(a[i], a[(i + 1) % a.Count], b[j], b[(j + 1) % b.Count]))
                        return true;
            return false;
        }

        private static bool Intersect(P p1, P p2, P q1, P q2)
        {
            double d1 = Cross(q1, q2, p1), d2 = Cross(q1, q2, p2), d3 = Cross(p1, p2, q1), d4 = Cross(p1, p2, q2);
            return (d1 > 0 && d2 < 0 || d1 < 0 && d2 > 0) && (d3 > 0 && d4 < 0 || d3 < 0 && d4 > 0);
        }

        // Whether the leg a-b comes within r of c.
        private static bool SegmentNear(P a, P b, P c, double r)
        {
            P d = b - a;
            double len2 = d.X * d.X + d.Y * d.Y;
            double t = len2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, ((c.X - a.X) * d.X + (c.Y - a.Y) * d.Y) / len2));
            return (a + d * t - c).Length < r - 1e-6;
        }

        // The nearest point to `p` clear of every circle by JoinPassNm (rings ClearStepNm apart, ClearDirections a ring; of a ring's
        // clear points the one nearest `toward`); none within ClearMostNm: `p`.
        private static P ClearNear(P p, P toward, Func<P, double, bool> inCircle)
        {
            for (double nm = ClearStepNm; nm <= ClearMostNm + 1e-9; nm += ClearStepNm)
            {
                P best = default;
                double bestNm = double.PositiveInfinity;
                for (int k = 0; k < ClearDirections; k++)
                {
                    double a = 2 * Math.PI * k / ClearDirections;
                    var q = new P(p.X + nm * Math.Sin(a), p.Y + nm * Math.Cos(a));
                    if (!inCircle(q, AllyRequests.JoinPassNm) && (q - toward).Length < bestNm)
                        (best, bestNm) = (q, (q - toward).Length);
                }
                if (!double.IsPositiveInfinity(bestNm))
                    return best;
            }
            return p;
        }

        private static double SideOf(P centre, P at, double headingDeg)
        {
            P d = at - centre;
            if (d.Length < 0.01)
                return 1;
            double bearing = Math.Atan2(d.X, d.Y) * 180 / Math.PI;
            return ((bearing - headingDeg) % 360 + 540) % 360 - 180 >= 0 ? 1 : -1;
        }
    }
}
