using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (0.25.1 TEST G3: like railway tracks) Each lane's own line on the map, side by side with the others
    // where they share water, rather than one line per segment that branches at a sharp junction. Made once with the network
    // (LaneNetwork.Build), nothing of it in the sim: the segments, their quality and the tooltips are as before; only the drawing reads it.
    // - Its centreline (LaneTrack.Points, a point per sample of its route, every LaneNetwork.SampleNm): on a segment another lane laid, the
    //   point on that segment's line nearest its sample (so every lane through a segment runs on the same line there); on its own, its
    //   route's sample; between the two a smooth blend over about BlendNm (the pull towards the shared line, weighed by how much of the lane
    //   round it is shared: two passes of a running mean, Smooth; a sample of its own near the stretch takes its nearest pull, Extend), so a lane peels off a trunk on a curve, not at a corner. Its points lie between its route's sample and
    //   the trunk's line, both over water and in sight of each other (the merge, LaneNetwork.Lay), so it stays at sea as they do.
    // - Its offset (LaneTrack.Offsets, in tracks' widths, + to the left of its way): on each segment, the lanes through it are put in an
    //   order from right to left (LaneSegment.TrackOrder: Order), each its slot, the middle of them on the segment's line; smoothed along
    //   the lane as the centreline is, so a lane moves over gently where another joins or leaves. The globe puts a width on the ground,
    //   GlobeLanes.GapNm (Core/Sim/Lanes/LaneGeoTracks, UI/Map/GlobeLanes).
    // - The order, the same along a shared stretch so tracks never cross on it: two lanes compared by where they part, walked from the
    //   segment along the travel of the one first by key (forward first, to where lanes fan out to their bases; back to where they come
    //   from if they don't part ahead): the one that turns off to the left, seen along that walk, takes the left track (Compare). Every
    //   segment of a stretch two lanes share finds the same parting, so their order stays the same along it. Lanes that never part
    //   (none here: a lane is a depot and a base): by key.
    // Cheap: a few passes over each lane's samples, the segments' points searched only for its samples on another lane's segment.
    internal static class LaneTracks
    {
        // How long a peel-off, a join or a move over is (each of the two passes of the mean a quarter of it on either side).
        public const double BlendNm = 50;
        // How far back the heading at a parting is taken, and how far past it the two lanes are looked at.
        public const double HeadNm = 10, LookNm = 40;
        // A move onto the shared line that changes more than this between two samples is a jump (onto another trunk), smoothed over.
        // (Measured flat at the sample's latitude.)
        // ((Rework F3b) 2.5, was 3: the chain's Black Sea lanes in Hold the Gap kept a move of 2.9 nm in one sample off Cape Chersonesus,
        // a kink of 7.7 nm with the sample's own step; the Norfolk trunks one of 2.5 nm in mid-Atlantic: 2.)
        private const double JumpNm = 2;
        // How many times jumps are looked for and smoothed over, each time with a wider window.
        private const int SmoothPasses = 4;

        // ((0.25.1 TEST 3, item 2: "look at Faslane") How far a track may be moved off its centreline on either side: the water across it,
        // measured from its centreline point along the left and the right of its way in RoomStepNm steps, MaxRoomNm at most (open water),
        // the least of the point's and its neighbours' (a narrow place a sample misses still counts). A point on land has none: every lane
        // there drawn on its centreline (Faslane's fourteen leave the Gare Loch, a land pixel at the heightmap's 0.05°, as one line). The
        // map caps each track's offset by it (LaneGeoTracks.OffsetFlagged): a bundle never spreads over an island beside it, as far as the
        // heightmap knows.
        public const double RoomStepNm = 0.5, MaxRoomNm = 8;

        public static void Make(LaneNetwork network, Func<GeoPoint, GeoPoint, bool> clear = null, Func<GeoPoint, bool> water = null)
        {
            var tracks = new List<LaneTrack>();
            foreach (SupplyLane lane in network.Lanes)
            {
                lane.Track = null;
                if (lane.Samples == null || lane.SampleOn == null || lane.Samples.Count < 2)
                    continue;
                lane.Track = Runs(lane);
                tracks.Add(lane.Track);
            }
            foreach (LaneSegment segment in network.Segments)
                segment.TrackOrder = Order(segment);
            foreach (LaneTrack track in tracks)
            {
                Centre(track, clear);
                Room(track, water);
            }
        }

        // The water either side of each centreline point (see RoomStepNm); none measured (no `water`): MaxRoomNm everywhere.
        private static void Room(LaneTrack track, Func<GeoPoint, bool> water)
        {
            int n = track.Points.Count;
            var left = new double[n];
            var right = new double[n];
            double lx = 0, ly = 0;
            for (int i = 0; i < n; i++)
            {
                if (water == null)
                {
                    left[i] = right[i] = MaxRoomNm;
                    continue;
                }
                var (ex, ny) = Local(track.Points[Math.Max(0, i - 1)], track.Points[Math.Min(n - 1, i + 1)]);
                double length = Math.Sqrt(ex * ex + ny * ny);
                // (Left of a way east `ex`, north `ny` is west `-ny`, north `ex`; no way (one point): the last one's.)
                if (length > 1e-9)
                    (lx, ly) = (-ny / length, ex / length);
                left[i] = Reach(track.Points[i], lx, ly, water);
                right[i] = Reach(track.Points[i], -lx, -ly, water);
            }
            track.RoomLeft = new double[n];
            track.RoomRight = new double[n];
            for (int i = 0; i < n; i++)
            {
                int a = Math.Max(0, i - 1), b = Math.Min(n - 1, i + 1);
                track.RoomLeft[i] = Math.Min(left[i], Math.Min(left[a], left[b]));
                track.RoomRight[i] = Math.Min(right[i], Math.Min(right[a], right[b]));
            }
        }

        // How far from `p` the water goes towards east `ex`, north `ny` (a unit way, nm): 0 if `p` is on land, else the last step over water
        // before land, MaxRoomNm at most.
        private static double Reach(GeoPoint p, double ex, double ny, Func<GeoPoint, bool> water)
        {
            if (!water(p))
                return 0;
            if (ex == 0 && ny == 0)
                return MaxRoomNm;
            double cos = Math.Max(0.05, Math.Cos(p.Lat * Math.PI / 180));
            for (double d = RoomStepNm; d <= MaxRoomNm + 1e-9; d += RoomStepNm)
                if (!water(new GeoPoint(p.Lat + ny * d / 60, p.Lon + ex * d / (60 * cos))))
                    return d - RoomStepNm;
            return MaxRoomNm;
        }

        // The lane's samples' segments (a sample left without one takes its neighbour's) and their runs, each with its way along its segment.
        private static LaneTrack Runs(SupplyLane lane)
        {
            int n = lane.Samples.Count;
            var on = new LaneSegment[n];
            Array.Copy(lane.SampleOn, on, Math.Min(n, lane.SampleOn.Length));
            for (int i = 1; i < n; i++)
                on[i] ??= on[i - 1];
            for (int i = n - 2; i >= 0; i--)
                on[i] ??= on[i + 1];
            var track = new LaneTrack { Lane = lane, On = on };
            int start = 0;
            for (int i = 1; i <= n; i++)
            {
                if (i < n && on[i] == on[start])
                    continue;
                if (on[start] != null)
                    track.Runs.Add(new LaneRun { Segment = on[start], Start = start, End = i - 1, Way = WayOf(on[start], lane.Samples, start, i - 1) });
                start = i;
            }
            return track;
        }

        // +1 if the lane runs along the segment's points in their order from `start` to `end`, -1 against them (a run of one sample: its
        // neighbours looked at).
        private static int WayOf(LaneSegment segment, List<GeoPoint> samples, int start, int end)
        {
            if (segment.Points.Count < 2)
                return 1;
            double along = Project(segment.Points, samples[end]).Along - Project(segment.Points, samples[start]).Along;
            if (Math.Abs(along) < 0.5)
                along = Project(segment.Points, samples[Math.Min(samples.Count - 1, end + 1)]).Along - Project(segment.Points, samples[Math.Max(0, start - 1)]).Along;
            return along < 0 ? -1 : 1;
        }

        // The lanes through a segment from right to left (along its points' order): by how many of the others each is left of, then by
        // Compare between those level, an insertion sort (stable). ((Pearl Harbor topping up Yokosuka) Compare isn't always
        // transitive: the trunk into Yokosuka, parting from its lanes the other way, made a cycle (Pearl's left of Maizuru's, Maizuru's of
        // Sasebo's, Sasebo's of Pearl's), and a plain insertion sort by Compare then put Maizuru's right of Ominato's against their own
        // Compare, crossing them where the stretch went on without the trunk. Counting wins orders every pair of lanes off a cycle by
        // their own Compare, as before; lanes on one may still differ from a neighbouring segment's order, a small crossing where the trunk
        // leaves at worst: Compare itself stays non-transitive.)
        private static List<SupplyLane> Order(LaneSegment segment)
        {
            var lanes = new List<SupplyLane>();
            foreach (SupplyLane lane in segment.Lanes)
                if (lane.Track != null)
                    lanes.Add(lane);
            var wins = new Dictionary<SupplyLane, int>();
            foreach (SupplyLane x in lanes)
            {
                int n = 0;
                foreach (SupplyLane y in lanes)
                    if (!ReferenceEquals(x, y) && Compare(segment, x.Track, y.Track) > 0)
                        n++;
                wins[x] = n;
            }
            int Before(SupplyLane x, SupplyLane y) => wins[x] != wins[y] ? wins[x].CompareTo(wins[y]) : Compare(segment, x.Track, y.Track);
            var order = new List<SupplyLane>();
            foreach (SupplyLane lane in lanes)
            {
                int at = order.Count;
                while (at > 0 && Before(lane, order[at - 1]) < 0)
                    at--;
                order.Insert(at, lane);
            }
            return order;
        }

        // Which of two lanes through `segment` takes the track more to the left, along the segment's points: +1 `x`, -1 `y` (see the class).
        public static int Compare(LaneSegment segment, LaneTrack x, LaneTrack y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            int byKey = string.CompareOrdinal(x.Lane.SideId + ":" + x.Lane.Key, y.Lane.SideId + ":" + y.Lane.Key) < 0 ? -1 : 1;
            int rx = x.RunOf(segment), ry = y.RunOf(segment);
            if (rx < 0 || ry < 0)
                return byKey;
            int wx = x.Runs[rx].Way, wy = y.Runs[ry].Way;
            // (The walk along the travel of the lane first by key: the same walk for every segment of the stretch they share.)
            int wc = byKey < 0 ? wx : wy;
            foreach (int walk in new[] { 1, -1 })
            {
                int sx = walk * (wx == wc ? 1 : -1), sy = walk * (wy == wc ? 1 : -1);
                int kx = rx, ky = ry;
                while (kx + sx >= 0 && kx + sx < x.Runs.Count && ky + sy >= 0 && ky + sy < y.Runs.Count
                       && ReferenceEquals(x.Runs[kx + sx].Segment, y.Runs[ky + sy].Segment))
                {
                    kx += sx;
                    ky += sy;
                }
                int dx = sx > 0 ? x.Runs[kx].End : x.Runs[kx].Start, dy = sy > 0 ? y.Runs[ky].End : y.Runs[ky].Start;
                List<GeoPoint> xs = x.Lane.Samples, ys = y.Lane.Samples;
                // ((The parting where the first of them leaves: a lane may run through only part of a segment, Yokosuka's to Ominato
                // through the start of the trunk south-west) The other's sample nearest it on its run there.)
                int jy = Nearest(ys, y.Runs[ky], xs[dx]);
                if (sy > 0 ? jy < dy : jy > dy)
                    dy = jy;
                else
                    dx = Nearest(xs, x.Runs[kx], ys[dy]);
                GeoPoint parting = xs[dx];
                GeoPoint back = Walk(xs, dx, -sx, HeadNm);
                double ax = Turn(back, parting, Walk(xs, dx, sx, LookNm)), ay = Turn(back, parting, Walk(ys, dy, sy, LookNm));
                if (Math.Abs(ax - ay) > 1e-3)
                    // (More to the left along the walk; the walk runs along the segment's points `wc * walk`.)
                    return (ax > ay ? 1 : -1) * wc * walk;
            }
            return byKey;
        }

        // The lane's sample on `run` nearest `p`.
        private static int Nearest(List<GeoPoint> samples, LaneRun run, GeoPoint p)
        {
            int best = run.Start;
            double bestNm = double.MaxValue;
            for (int i = run.Start; i <= run.End; i++)
            {
                double nm = GeoPoint.DistanceNm(samples[i], p);
                if (nm < bestNm)
                    (best, bestNm) = (i, nm);
            }
            return best;
        }

        // The sample `nm` along the lane from sample `i` (`step` +1 onward, -1 back), or its last one that way.
        private static GeoPoint Walk(List<GeoPoint> samples, int i, int step, double nm)
        {
            double gone = 0;
            int at = i;
            while (at + step >= 0 && at + step < samples.Count && gone < nm)
            {
                gone += GeoPoint.DistanceNm(samples[at], samples[at + step]);
                at += step;
            }
            return samples[at];
        }

        // The turn from the heading `back`→`at` to `at`→`to`, in radians, + to the left; 0 when `to` is (nearly) `at`.
        private static double Turn(GeoPoint back, GeoPoint at, GeoPoint to)
        {
            var (hx, hy) = Local(at, back);
            (hx, hy) = (-hx, -hy);
            var (vx, vy) = Local(at, to);
            if (vx * vx + vy * vy < 0.25)
                return 0;
            if (hx * hx + hy * hy < 1e-6)
                return Math.Atan2(vy, vx);
            return Math.Atan2(hx * vy - hy * vx, hx * vx + hy * vy);
        }

        // `p` from `origin` in nm, east and north (flat over these distances).
        private static (double X, double Y) Local(GeoPoint origin, GeoPoint p) =>
            (GeoPoint.Lon180(p.Lon - origin.Lon) * 60 * Math.Cos(origin.Lat * Math.PI / 180), (p.Lat - origin.Lat) * 60);

        // The point of a line nearest `p`, and how far along the line it is (nm, flat round `p`).
        public static (GeoPoint Point, double Along) Project(IReadOnlyList<GeoPoint> line, GeoPoint p)
        {
            double cos = Math.Cos(p.Lat * Math.PI / 180);
            double bestD = double.MaxValue, bestAlong = 0, gone = 0;
            GeoPoint best = line[0];
            var (ax, ay) = Local(p, line[0]);
            if (line.Count == 1)
                return (best, 0);
            for (int i = 1; i < line.Count; i++)
            {
                var (bx, by) = Local(p, line[i]);
                double dx = bx - ax, dy = by - ay, length = dx * dx + dy * dy;
                double t = length < 1e-12 ? 0 : Math.Max(0, Math.Min(1, -(ax * dx + ay * dy) / length));
                double x = ax + t * dx, y = ay + t * dy, d = x * x + y * y;
                if (d < bestD)
                {
                    bestD = d;
                    bestAlong = gone + t * Math.Sqrt(length);
                    best = new GeoPoint(p.Lat + y / 60, p.Lon + (cos > 1e-6 ? x / (60 * cos) : 0));
                }
                gone += Math.Sqrt(length);
                (ax, ay) = (bx, by);
            }
            return (best, bestAlong);
        }

        // The track's centreline and offsets (see the class).
        private static void Centre(LaneTrack track, Func<GeoPoint, GeoPoint, bool> clear)
        {
            SupplyLane lane = track.Lane;
            List<GeoPoint> samples = lane.Samples;
            int n = samples.Count;
            var along = new double[n];
            for (int i = 1; i < n; i++)
                along[i] = along[i - 1] + GeoPoint.DistanceNm(samples[i - 1], samples[i]);
            var own = new HashSet<LaneSegment>(lane.OwnSegments ?? new List<LaneSegment>());
            // The pull of each sample on another lane's segment towards its line (degrees), and whether it has one.
            var pullLat = new double[n];
            var pullLon = new double[n];
            var shared = new double[n];
            var target = new double[n];
            foreach (LaneRun run in track.Runs)
            {
                List<SupplyLane> order = run.Segment.TrackOrder;
                int slot = order?.IndexOf(lane) ?? -1;
                double offset = slot < 0 ? 0 : (slot - (order.Count - 1) / 2.0) * run.Way;
                bool other = !own.Contains(run.Segment) && run.Segment.Points.Count >= 2;
                for (int i = run.Start; i <= run.End; i++)
                {
                    target[i] = offset;
                    if (!other)
                        continue;
                    GeoPoint q = Project(run.Segment.Points, samples[i]).Point;
                    pullLat[i] = q.Lat - samples[i].Lat;
                    pullLon[i] = GeoPoint.Lon180(q.Lon - samples[i].Lon);
                    shared[i] = 1;
                }
            }
            // ((The blend) A sample of its own near a shared stretch takes the nearest shared sample's pull, weighed by how much of the
            // stretch round it is shared: none deep in its own water, all of it deep in the trunk.)
            Extend(pullLat, pullLon, shared, along, BlendNm / 2);
            double quarter = BlendNm / 4;
            double[] weight = Smooth(Smooth(shared, along, quarter), along, quarter);
            track.Offsets = Smooth(Smooth(target, along, quarter), along, quarter);
            var moveLat = new double[n];
            var moveLon = new double[n];
            for (int i = 0; i < n; i++)
            {
                double w = Math.Max(0, Math.Min(1, weight[i]));
                (moveLat[i], moveLon[i]) = (w * pullLat[i], w * pullLon[i]);
            }
            // ((A lane from one trunk onto another beside it, Cam Ranh Bay's to Singapore from Surabaya's onto Lumut's; a short stretch of
            // its own between two, Norfolk's to Halifax off Cape Charles) Where its move changes by more than JumpNm between two samples, the
            // move smoothed round there: wholly near it, not at all from twice the window; looked at again with a wider window, a few
            // times, until none is left (no kink of more than 1.5 samples' step). Then, never pulled across land (Land).
            Land(samples, along, moveLat, moveLon, clear);
            for (int pass = 1; pass <= SmoothPasses; pass++)
            {
                var jumps = new List<double>();
                for (int i = 1; i < n; i++)
                {
                    double cos = Math.Cos(samples[i].Lat * Math.PI / 180);
                    double dLat = (moveLat[i] - moveLat[i - 1]) * 60, dLon = (moveLon[i] - moveLon[i - 1]) * 60 * cos;
                    if (dLat * dLat + dLon * dLon > JumpNm * JumpNm)
                        jumps.Add((along[i - 1] + along[i]) / 2);
                }
                if (jumps.Count == 0)
                    break;
                double window = quarter * pass;
                double[] smoothLat = Smooth(Smooth(moveLat, along, window), along, window), smoothLon = Smooth(Smooth(moveLon, along, window), along, window);
                for (int i = 0; i < n; i++)
                {
                    double nearest = double.MaxValue;
                    foreach (double at in jumps)
                        nearest = Math.Min(nearest, Math.Abs(along[i] - at));
                    double m = nearest <= window ? 1 : nearest >= 4 * window ? 0 : 0.5 + 0.5 * Math.Cos(Math.PI * (nearest - window) / (3 * window));
                    moveLat[i] += m * (smoothLat[i] - moveLat[i]);
                    moveLon[i] += m * (smoothLon[i] - moveLon[i]);
                }
                Land(samples, along, moveLat, moveLon, clear);
            }
            track.Points = new List<GeoPoint>(n);
            for (int i = 0; i < n; i++)
                track.Points.Add(new GeoPoint(samples[i].Lat + moveLat[i], samples[i].Lon + moveLon[i]));
            track.MaxOffset = 0;
            foreach (double o in track.Offsets)
                track.MaxOffset = Math.Max(track.MaxOffset, Math.Abs(o));
        }

        // ((Never pulled across land) A move whose way from the route's sample crosses land (a cape, an island between it and the trunk's
        // line) is taken from the moves before and after it that don't, in proportion along the lane: no jump on the line.
        private static void Land(List<GeoPoint> samples, double[] along, double[] moveLat, double[] moveLon, Func<GeoPoint, GeoPoint, bool> clear)
        {
            if (clear == null)
                return;
            int n = samples.Count;
            var bad = new bool[n];
            bool any = false;
            for (int i = 0; i < n; i++)
                if ((moveLat[i] != 0 || moveLon[i] != 0) && !clear(samples[i], new GeoPoint(samples[i].Lat + moveLat[i], samples[i].Lon + moveLon[i])))
                    any = bad[i] = true;
            for (int i = 0; any && i < n; i++)
            {
                if (!bad[i])
                    continue;
                int end = i;
                while (end + 1 < n && bad[end + 1])
                    end++;
                int before = i - 1, after = end + 1;
                for (int k = i; k <= end; k++)
                {
                    double t = before < 0 || after >= n ? 0 : (along[k] - along[before]) / Math.Max(1e-9, along[after] - along[before]);
                    (double lat0, double lon0) = before >= 0 ? (moveLat[before], moveLon[before]) : (0, 0);
                    (double lat1, double lon1) = after < n ? (moveLat[after], moveLon[after]) : (0, 0);
                    (moveLat[k], moveLon[k]) = before < 0 ? (lat1, lon1) : after >= n ? (lat0, lon0) : (lat0 + (lat1 - lat0) * t, lon0 + (lon1 - lon0) * t);
                }
                i = end;
            }
        }

        // Each sample with no pull of its own takes the nearest sample's that has one, within `nm` along the lane.
        private static void Extend(double[] lat, double[] lon, double[] has, double[] along, double nm)
        {
            int n = has.Length;
            var fromLat = (double[])lat.Clone();
            var fromLon = (double[])lon.Clone();
            int last = -1;
            var nearest = new int[n];
            var nearestNm = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (has[i] > 0)
                    last = i;
                nearest[i] = last;
                nearestNm[i] = last < 0 ? double.MaxValue : along[i] - along[last];
            }
            last = -1;
            for (int i = n - 1; i >= 0; i--)
            {
                if (has[i] > 0)
                    last = i;
                if (last >= 0 && along[last] - along[i] < nearestNm[i])
                {
                    nearest[i] = last;
                    nearestNm[i] = along[last] - along[i];
                }
            }
            for (int i = 0; i < n; i++)
            {
                if (has[i] > 0 || nearest[i] < 0 || nearestNm[i] > nm)
                    continue;
                lat[i] = fromLat[nearest[i]];
                lon[i] = fromLon[nearest[i]];
            }
        }

        // A running mean along the lane, over `half` nm either side of each sample.
        public static double[] Smooth(double[] values, double[] along, double half)
        {
            int n = values.Length;
            var result = new double[n];
            int lo = 0, hi = 0;
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                while (hi < n && along[hi] <= along[i] + half)
                    sum += values[hi++];
                while (lo < hi && along[lo] < along[i] - half)
                    sum -= values[lo++];
                result[i] = hi > lo ? sum / (hi - lo) : values[i];
            }
            return result;
        }
    }

    // (0.25.1 TEST G3) A lane's line on the map (LaneTracks): its centreline, a point per sample of its route; its offset at each, in tracks'
    // widths to the left of its way; the segment each is on; its runs through its segments, in order from its depot.
    internal sealed class LaneTrack
    {
        public SupplyLane Lane;
        public List<GeoPoint> Points;
        public double[] Offsets;
        public double MaxOffset;
        // (0.25.1 TEST 3) The water either side of each point, nm (LaneTracks.Room): a track's offset is capped by it on the map.
        public double[] RoomLeft, RoomRight;
        public LaneSegment[] On;
        public readonly List<LaneRun> Runs = new List<LaneRun>();

        public int RunOf(LaneSegment segment)
        {
            for (int i = 0; i < Runs.Count; i++)
                if (ReferenceEquals(Runs[i].Segment, segment))
                    return i;
            return -1;
        }
    }

    // A lane's run through one of its segments: its samples `Start` to `End`, along the segment's points (`Way` +1) or against them (-1).
    internal struct LaneRun
    {
        public LaneSegment Segment;
        public int Start, End, Way;
    }
}
