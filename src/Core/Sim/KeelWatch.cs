using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.23) What the keel watch turns a ship onto (KeelWatch.Look).
    internal sealed class KeelTurn
    {
        // Where its course meets water shallower than its draft.
        public GeoPoint Shallow;
        // The points it sails from where it is: to deep water and, sailing by waypoints, on to its next one on deep water (that one
        // not among them: it keeps it, and those after it). None and no Next: nowhere to turn for.
        public List<GeoPoint> Way = new List<GeoPoint>();
        // Its next waypoint moved to the deep water nearest it by sea (it lay in shallows); null: kept where it is.
        public GeoPoint? Next;
        // The course it is turned onto: for Way's first point.
        public double Course;

        public bool Turned => Way.Count > 0 || Next != null;
    }

    // (0.23: ships should not run aground in the first place; unsticking ships aground, dropped for it) The
    // keel watch, a few times a minute in a battle played (Game/Battle/BattleSession.WatchKeels): a ship the AI steers whose course
    // takes it into water shallower than `depth` (NavGrid.OpenWaterDepthM, a ship's) within AheadMinutes at its speed is turned toward
    // the nearest deep water, then back onto its path (Look). (0.23: it looked on the campaign's heightmap, which has
    // Kuroshima 37-60 m deep) The water is `water`'s, metres deep (in a battle the game's own terrain, else its seabed:
    // Game/Battle/BattleSession.KeelWater); the campaign's grid (`nav`) still finds the ways, checked on that water (SeaWays.Refine,
    // BattleOrders.LoneClearNm round).
    internal static class KeelWatch
    {
        // How often the battle looks (seconds of its clock); how far ahead: AheadMinutes at its speed, AheadLeastNm at least (room to
        // turn); a ship under UnderWayKnots isn't going anywhere.
        public const double LookSeconds = 15, AheadMinutes = 5, AheadLeastNm = 1, UnderWayKnots = 1;
        // Its course looked along every StepNm (the game's seabed has a pixel of 1/120°, some half a mile); a clear course looked for
        // TurnStepDeg at a time either side of its own; out of shallows, to the nearest open water by sea within OutNm.
        public const double StepNm = 0.25, TurnStepDeg = 15, OutNm = SeaWays.SnapNm;

        public static double AheadNm(double knots) => Math.Max(AheadLeastNm, knots * AheadMinutes / 60);

        // The campaign's heightmap as the water (no finer one at hand).
        public static Func<GeoPoint, double> Water(NavGrid nav) => p => nav.DepthM(p);

        // The first point along `course` from `at`, every StepNm out to `nm`, in water shallower than `depth` (or on land); null:
        // none. Where it is isn't looked at: it is already there.
        public static GeoPoint? Shallows(NavGrid nav, GeoPoint at, double course, double nm, int depth = NavGrid.OpenWaterDepthM) =>
            Shallows(Water(nav), at, course, nm, depth);

        public static GeoPoint? Shallows(Func<GeoPoint, double> water, GeoPoint at, double course, double nm, int depth = NavGrid.OpenWaterDepthM)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(nm / StepNm));
            for (int i = 1; i <= steps; i++)
            {
                GeoPoint p = GeoPoint.Offset(at, course, nm * i / steps);
                if (water(p) < depth)
                    return p;
            }
            return null;
        }

        // A ship at `at` making `knots` on `course`, or sailing by waypoints for `next` (its course then the leg to it, looked along
        // no farther than it: it turns there for the one after): null when nothing ahead within AheadNm is shallower than `depth`.
        // Else its turn:
        // - sailing for `next`: back to it on deep water (SeaWays: from shallows, out to the nearest open water by sea first; up to
        //   BattleOrders.WaySlack times the straight line, DefaultMaxNm at least; checked on `water`), round what lies between, its
        //   points before `next`; `next` itself moved to the deep water nearest it when it lies in shallows (SeaWays' snap). No such
        //   way (held): the way out to where it holds, if any;
        // - else (none of that), in shallows itself: the way by sea (NavGrid.FindPath) to the nearest open water by sea within OutNm
        //   (NavGrid.OpenWaterNear); the campaign's grid has it in open water: to the nearest water `depth` deep (FineWater.ClearNear);
        // - else the course nearest its own, TurnStepDeg at a time either side (the deeper end first), with nothing shallower within
        //   AheadNm, its end in open water first (NavGrid.IsOpenWater: some 3 nm off shallower), then any: that end.
        // None of these: a turn with no way (KeelTurn.Turned false).
        public static KeelTurn Look(NavGrid nav, GeoPoint at, double course, double knots, GeoPoint? next = null, int depth = NavGrid.OpenWaterDepthM) =>
            Look(nav, Water(nav), at, course, knots, next, depth);

        public static KeelTurn Look(NavGrid nav, Func<GeoPoint, double> water, GeoPoint at, double course, double knots, GeoPoint? next = null,
            int depth = NavGrid.OpenWaterDepthM)
        {
            if (knots < UnderWayKnots)
                return null;
            double reach = AheadNm(knots), ahead = reach;
            if (next is GeoPoint goal)
            {
                double toNext = GeoPoint.DistanceNm(at, goal);
                if (toNext < 0.1)
                    return null;
                course = GeoPoint.BearingDeg(at, goal);
                ahead = Math.Min(reach, toNext);
            }
            if (!(Shallows(water, at, course, ahead, depth) is GeoPoint shallow))
                return null;
            var turn = new KeelTurn { Shallow = shallow, Course = course };
            var fine = new FineWater(water);
            if (next is GeoPoint to)
                BackTo(nav, fine, at, to, depth, turn);
            if (!turn.Turned && water(at) < depth)
            {
                if (nav.OpenWaterNear(at, OutNm, depth) is GeoPoint open && GeoPoint.DistanceNm(at, open) >= 0.1)
                    turn.Way = (nav.FindPath(at, open) ?? new List<GeoPoint> { at, open }).Skip(1).ToList();
                else if (fine.ClearNear(at, depth, 0, OutNm) is GeoPoint deep && GeoPoint.DistanceNm(at, deep) >= 0.1)
                    turn.Way = new List<GeoPoint> { deep };
            }
            if (!turn.Turned && Clear(nav, water, at, course, reach, depth) is GeoPoint end)
                turn.Way = new List<GeoPoint> { end };
            if (turn.Way.Count > 0 && GeoPoint.DistanceNm(at, turn.Way[0]) >= 0.01)
                turn.Course = GeoPoint.BearingDeg(at, turn.Way[0]);
            return turn;
        }

        private static void BackTo(NavGrid nav, FineWater fine, GeoPoint at, GeoPoint to, int depth, KeelTurn turn)
        {
            double reach = Math.Max(SeaWays.DefaultMaxNm, GeoPoint.DistanceNm(at, to) * BattleOrders.WaySlack);
            List<GeoPoint> route = SeaWays.Route(nav, at, to, out bool held, depth, reach);
            List<GeoPoint> way = SeaWays.Refine(route, fine, depth, BattleOrders.LoneClearNm).Skip(1).ToList();
            if (!held)
            {
                // (Its end is `next` itself, open water; or the deep water SeaWays snapped it to.)
                GeoPoint end = way.Count > 0 ? way[way.Count - 1] : at;
                bool there = GeoPoint.DistanceNm(end, to) < 0.1;
                if (!there && fine.DepthAt(to) < depth)
                    turn.Next = end;
                if ((there || turn.Next != null) && way.Count > 0)
                    way.RemoveAt(way.Count - 1);
            }
            turn.Way = way;
        }

        private static GeoPoint? Clear(NavGrid nav, Func<GeoPoint, double> water, GeoPoint at, double course, double nm, int depth)
        {
            foreach (bool open in new[] { true, false })
                for (double off = TurnStepDeg; off <= 180 + 1e-9; off += TurnStepDeg)
                {
                    GeoPoint? best = null;
                    foreach (double turned in new[] { course + off, course - off })
                    {
                        GeoPoint end = GeoPoint.Offset(at, turned, nm);
                        if ((open && !nav.IsOpenWater(end, depth)) || Shallows(water, at, turned, nm, depth) != null)
                            continue;
                        if (best == null || water(end) > water(best.Value))
                            best = end;
                    }
                    if (best != null)
                        return best;
                }
            return null;
        }
    }
}
