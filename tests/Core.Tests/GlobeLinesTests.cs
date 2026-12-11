using System;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;

// ((Globe map, package 3: lines on the sphere) What UI/Map/GlobeLines hands the game's line renderer (Core/Geo/GlobePath): a line's
// points every degree along the flat map's straight legs, the short way across the date line, its ends kept; the dash arrays read as the game
// reads its own; an airway's band a box either side of its leg; and the slots' ledger (the high-water rule and polylines before polygons).
internal static class GlobeLinesTests
{
    // A 10 degree leg along a parallel: 11 points, every one on the parallel, a degree apart, the ends exactly.
    public static void DensifyFollowsTheParallel()
    {
        var (lat, lon) = GlobePath.Densify(new[] { 40.0, 40.0 }, new[] { 120.0, 130.0 }, 1.0);
        Assert.True(lat.Length == 11 && lon.Length == 11, $"{lat.Length} points, not 11");
        for (int i = 0; i < lat.Length; i++)
        {
            Assert.True(lat[i] == 40, $"point {i} off the parallel: {lat[i]}");
            Assert.True(Math.Abs(lon[i] - (120 + i)) < 1e-9, $"point {i} at {lon[i]}, not {120 + i}");
        }
        Assert.True(lon[0] == 120 && lon[10] == 130, "the ends kept exactly");
    }

    // 170E to 170W: across the date line the short way (21 points, 20 degrees), every longitude within -180..180; and the theatre's
    // continuous longitudes (190 for 170W) give the same line.
    public static void DensifyCrossesTheDateLineTheShortWay()
    {
        var (lat, lon) = GlobePath.Densify(new[] { 10.0, 10.0 }, new[] { 170.0, -170.0 }, 1.0);
        Assert.True(lat.Length == 21, $"{lat.Length} points, not 21 (the short way)");
        Assert.True(lon.All(l => l >= -180 && l <= 180), "longitudes within -180..180");
        Assert.True(Math.Abs(Math.Abs(lon[10]) - 180) < 1e-9, $"the middle point on the date line: {lon[10]}");
        Assert.True(lon[0] == 170 && lon[20] == -170, "the ends kept");
        var (_, continuous) = GlobePath.Densify(new[] { 10.0, 10.0 }, new[] { 170.0, 190.0 }, 1.0);
        Assert.True(continuous.Length == 21 && continuous.Zip(lon, (a, b) => Math.Abs(a - b) < 1e-9).All(x => x), "190 drawn as 170W");
    }

    // A leg under the step: unchanged; a line of one point or none: as it is.
    public static void DensifyLeavesShortLegs()
    {
        var (lat, lon) = GlobePath.Densify(new[] { 1.0, 1.5, 1.2 }, new[] { 100.0, 100.4, 100.9 }, 1.0);
        Assert.True(lat.Length == 3 && lat[1] == 1.5 && lon[2] == 100.9, $"{lat.Length} points, not the 3 given");
        Assert.True(GlobePath.Densify(new[] { 5.0 }, new[] { 200.0 }, 1).Lon.Single() == -160, "one point, wrapped");
        Assert.True(GlobePath.Densify(new double[0], new double[0], 1).Lat.Length == 0, "none");
    }

    // The rail's ties "0.25 2.5" at 4.5 px: a dash of 1.125 px every 11.25; a width under 1 counts as 1; empty is solid; one number a dash
    // and a gap alike (the game's MapPath.ParseDashUnits); commas as spaces; a negative or a zero gap solid.
    public static void DashPxAsTheGameReadsIt()
    {
        var (dash, gap) = GlobePath.DashPx("0.25 2.5", 4.5f);
        Assert.True(Math.Abs(dash - 1.125) < 1e-5 && Math.Abs(gap - 11.25) < 1e-5, $"ties {dash}/{gap}");
        (dash, gap) = GlobePath.DashPx("6,4", 0.6f);
        Assert.True(dash == 6 && gap == 4, $"a hairline counts as 1 px: {dash}/{gap}");
        Assert.True(GlobePath.DashPx(null, 2) == (0f, 0f) && GlobePath.DashPx("  ", 2) == (0f, 0f), "empty: solid");
        Assert.True(GlobePath.DashPx("3", 2) == (6f, 6f), "one number: dash and gap alike");
        Assert.True(GlobePath.DashPx("-1 2", 2) == (0f, 0f) && GlobePath.DashPx("2 0", 2) == (0f, 0f), "negative or no gap: solid");
    }

    // An airway leg due east at 30N, 60 nm either side: its corners a degree north and south of each end.
    public static void BandIsABoxRoundTheLeg()
    {
        var (lat, lon) = GlobePath.Band(new GeoPoint(30, 120), new GeoPoint(30, 130), 60);
        Assert.True(lat.Length == 4, "four corners");
        Assert.InRange(lat[0], 30.95, 31.05, "a's left (north)");
        Assert.InRange(lat[3], 28.95, 29.05, "a's right (south)");
        Assert.InRange(lon[0], 119.99, 120.01, "a's corners over a");
        Assert.InRange(lon[1], 129.99, 130.01, "b's corners over b");
        var (_, across) = GlobePath.Band(new GeoPoint(10, 179.5), new GeoPoint(10, 180.5), 30);
        Assert.True(across.All(l => l > 178 && l < 182), $"continuous across the date line: {string.Join(", ", across)}");
    }

    // The high-water rule: a source that wrote 300 lines, then 50, writes the other 250 slots too (hidden, no points), each as the kind it had.
    public static void SlotLedgerKeepsTheHighWater()
    {
        var ledger = new GlobeSlotLedger();
        int Render(int lines, int polygons, out int spares)
        {
            int n = 0;
            for (int i = 0; i < lines; i++)
                ledger.Opened(n++, false);
            for (int i = 0; i < polygons; i++)
                ledger.Opened(n++, true);
            spares = ledger.HighWater - n;
            return n;
        }
        Render(298, 2, out int first);
        Assert.True(first == 0 && ledger.HighWater == 300, $"first render: {ledger.HighWater} slots, {first} spare");
        Render(50, 0, out int spares);
        Assert.True(spares == 250 && ledger.HighWater == 300, $"after shrinking: {spares} spare slots written hidden, not 250");
        Assert.True(ledger.IsPolygon(298) && ledger.IsPolygon(299) && !ledger.IsPolygon(100), "a spare keeps the kind it had (no re-made entity)");
        ledger.Reset();
        Assert.True(ledger.HighWater == 0, "a new overlay starts again");
    }

    // Polylines before polygons, each in its own order.
    public static void SlotOrderPutsPolylinesFirst()
    {
        int[] order = GlobeSlotLedger.Order(new[] { true, false, false, true, false });
        Assert.True(order.SequenceEqual(new[] { 1, 2, 4, 0, 3 }), $"order {string.Join(",", order)}");
    }

    // (The sources' whole walk (GlobeSlotLedger.Walk): order, slots opened, spares after a shrink, kinds kept.)
    public static void SlotWalkCountsTheSpares()
    {
        var ledger = new GlobeSlotLedger();
        var (order, spares) = ledger.Walk(new[] { false, true, false });
        Assert.True(order.SequenceEqual(new[] { 0, 2, 1 }) && spares == 0 && ledger.HighWater == 3, $"first walk: {string.Join(",", order)}, {spares} spare");
        (order, spares) = ledger.Walk(new[] { false });
        Assert.True(order.Length == 1 && spares == 2 && ledger.IsPolygon(2) && !ledger.IsPolygon(1), $"after shrinking: {spares} spare, kinds kept");
    }

    // (Edges: a leg of no length kept as it is; a dash of 0 with a gap; a continuous-longitude leg over 180 degrees drawn the
    // short way (documented: our theatres' legs are all far shorter); a band near the pole still a box of four corners.)
    public static void EdgesOfThePaths()
    {
        var (lat, lon) = GlobePath.Densify(new[] { 10.0, 10.0, 12.0 }, new[] { 100.0, 100.0, 100.0 }, 1.0);
        Assert.True(lat.Length == 4 && lat[1] == 10 && lat[2] == 11, $"a zero-length leg: {lat.Length} points");
        Assert.True(GlobePath.DashUnits("0 3") == (0f, 3f), "dash 0, gap 3");
        var (_, wide) = GlobePath.Densify(new[] { 0.0, 0.0 }, new[] { 10.0, 200.0 }, 10.0);
        Assert.True(wide.Length == 18 && wide.All(l => l >= -180 && l <= 180) && wide[1] < 10, $"190 degrees east drawn 170 degrees west: {wide.Length} points, second at {wide[1]}");
        var (bLat, bLon) = GlobePath.Band(new GeoPoint(89.5, 0), new GeoPoint(89.5, 90), 10);
        Assert.True(bLat.Length == 4 && bLat.All(l => !double.IsNaN(l) && l <= 90) && bLon.All(l => !double.IsNaN(l)), "a band near the pole: four real corners");
        var (bl, bo) = GlobePath.Beside(new[] { 5.0, 5.0, 6.0 }, new[] { 50.0, 50.0, 50.0 }, 1, false);
        Assert.True(bl.All(l => !double.IsNaN(l)) && bo.All(l => !double.IsNaN(l)), "beside a line with a repeated point: no NaN");
    }

    // (Package 3, second part) Thinning: points on a straight course dropped, a bend kept, the ends always; no tolerance keeps all.
    public static void ThinDropsOnlyWhatLiesOnTheCourse()
    {
        double[] lat = { 0, 0, 0, 0, 1 }, lon = { 0, 0.5, 1, 1.5, 1.5 };
        var (tLat, tLon) = GlobePath.Thin(lat, lon, 0.0005);
        Assert.True(tLat.Length == 3 && tLon[1] == 1.5 && tLat[1] == 0, $"thinned to {tLat.Length}: the ends and the corner");
        var (wLat, _) = GlobePath.Thin(new[] { 0.0, 0.0003, 0.0 }, new[] { 0.0, 1.0, 2.0 }, 0.0005);
        Assert.True(wLat.Length == 2, "a wobble under the tolerance dropped");
        Assert.True(GlobePath.Thin(lat, lon, 0).Lat.Length == 5, "no tolerance: all kept");
    }

    // A line moved beside itself on the ground: a northbound meridian's left is west, 1 nm = 1/60 degree at the equator, 1/30 at 60 N.
    public static void BesideIsSquareOnTheGround()
    {
        var (_, lon0) = GlobePath.Beside(new[] { 0.0, 1.0 }, new[] { 100.0, 100.0 }, 1, false);
        Assert.InRange(lon0[0], 100 - 1.0 / 60 - 1e-6, 100 - 1.0 / 60 + 1e-6, "the equator, 1 nm left of north");
        var (_, lon60) = GlobePath.Beside(new[] { 60.0, 61.0 }, new[] { 100.0, 100.0 }, -1, false);
        Assert.InRange(lon60[0], 100 + 1.0 / 30 - 1e-4, 100 + 1.0 / 30 + 1e-4, "60 N, 1 nm right of north");
    }

    // Arrowheads: one every 10 nm along a degree of the equator, attacked from the north, tips 2 nm north of the line; none where nobody attacks.
    public static void ArrowheadsOnTheAttackersSide()
    {
        var heads = GlobePath.Arrowheads(new[] { 0.0, 0.0 }, new[] { 100.0, 101.0 }, false, s => 1, 10, 3, 2, 100);
        Assert.True(heads.Count == 6, $"{heads.Count} arrowheads, not 6");
        Assert.InRange(heads[0].Lat[1], 2.0 / 60 - 1e-6, 2.0 / 60 + 1e-6, "the tip 2 nm north");
        Assert.True(heads[0].Lat[0] > heads[0].Lat[1] && heads[0].Lat[2] > heads[0].Lat[1], "the wings further north: pointing south, at the defender");
        Assert.True(GlobePath.Arrowheads(new[] { 0.0, 0.0 }, new[] { 100.0, 101.0 }, false, s => 0, 10, 3, 2, 100).Count == 0, "none unattacked");
        Assert.True(GlobePath.Arrowheads(new[] { 0.0, 0.0 }, new[] { 100.0, 101.0 }, false, s => -1, 10, 3, 2, 4).Count == 4, "at most `most`");
    }

    // The lanes' tracks on the ground: a southbound lane's +1 track 1 nm east (left of south), at 30 N 1/60/cos 30 degrees;
    // a room of 0.3 nm caps it; 0 stays; a lane running north-east at 45 N moved square to its way on the ground; a point that runs back dropped.
    public static void LaneTracksOnTheGround()
    {
        double[] lat = { 31, 30, 29 }, lon = { 140, 140, 140 }, tanLon = { 0, 0, 0 }, tanLat = { -1, -1, -1 };
        var (_, east) = LaneGeoTracks.Offset(lat, lon, new[] { 1.0, 1, 1 }, tanLon, tanLat, null, null, 1);
        double want = 1.0 / 60 / Math.Cos(30 * Math.PI / 180);
        Assert.InRange(east[1] - 140, want - 1e-6, want + 1e-6, "1 nm east at 30 N");
        var (_, capped) = LaneGeoTracks.Offset(lat, lon, new[] { 1.0, 1, 1 }, tanLon, tanLat, new[] { 0.3, 0.3, 0.3 }, new[] { 5.0, 5, 5 }, 1);
        Assert.InRange(capped[1] - 140, 0.3 * want - 1e-6, 0.3 * want + 1e-6, "capped at 0.3 nm");
        var (_, still) = LaneGeoTracks.Offset(lat, lon, new[] { 0.0, 0, 0 }, tanLon, tanLat, null, null, 1);
        Assert.True(still.All(l => l == 140), "units 0 on the centreline");
        double[] nLat = { 44.9, 45, 45.1 }, nLon = { 9.9, 10, 10.1 }, way = { 0.2, 0.2, 0.2 };
        var (oLat, oLon) = LaneGeoTracks.Offset(nLat, nLon, new[] { 2.0, 2, 2 }, way, way, null, null, 1);
        double cos = Math.Cos(45 * Math.PI / 180);
        double offE = (oLon[1] - 10) * cos * 60, offN = (oLat[1] - 45) * 60, wayE = 0.2 * cos, wayN = 0.2;
        Assert.InRange((offE * wayE + offN * wayN) / Math.Sqrt(wayE * wayE + wayN * wayN), -1e-6, 1e-6, "square to the way on the ground");
        Assert.InRange(Math.Sqrt(offE * offE + offN * offN), 2 - 1e-3, 2 + 1e-3, "2 nm off");
        var (bentLat, _) = LaneGeoTracks.Offset(new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 0.0, 0.01, 0.02, 0.03 }, new[] { 0.0, -9, 0, 0 },
                                                 new[] { 1.0, 1, 1, 1 }, new[] { 0.0, 1, -1, 0 }, null, null, 1);
        Assert.True(bentLat.Length < 4, $"the point that runs back dropped: {bentLat.Length} kept");
    }

    // The sphere hover: to a meridian leg the longitude gap times cos lat; past an end to the end; the nearest of three; across 180.
    public static void GlobeHitOnTheSphere()
    {
        double nm = GlobeHit.LegNm(new GeoPoint(60, 11), new GeoPoint(59, 10), new GeoPoint(61, 10));
        Assert.InRange(nm, 30 - 0.2, 30 + 0.2, "1 degree of longitude at 60 N is 30 nm");
        double end = GlobeHit.LegNm(new GeoPoint(0, 0), new GeoPoint(1, 0), new GeoPoint(2, 0));
        Assert.InRange(end, 60 - 0.1, 60 + 0.1, "past the end: to the end");
        var lines = new System.Collections.Generic.List<System.Collections.Generic.IReadOnlyList<GeoPoint>>
        {
            new[] { new GeoPoint(0, 0), new GeoPoint(0, 1) }, new[] { new GeoPoint(0.5, 0), new GeoPoint(0.5, 1) }, new[] { new GeoPoint(2, 0), new GeoPoint(2, 1) },
        };
        Assert.True(GlobeHit.Nearest(new GeoPoint(0.4, 0.5), lines, 20) == 1, "the nearest of three");
        Assert.True(GlobeHit.Nearest(new GeoPoint(5, 0.5), lines, 20) == -1, "none within the tolerance");
        double across = GlobeHit.LegNm(new GeoPoint(0.1, 180), new GeoPoint(0, 179.5), new GeoPoint(0, 200.5));
        Assert.InRange(across, 6 - 0.1, 6 + 0.1, "across 180 (continuous longitudes)");
    }

    // The front's glow ribbon: as wide on the ground at 60 N as at the equator; a northbound line's left side is west.
    public static void LineRibbonWidthOnTheGround()
    {
        foreach (double at in new[] { 0.0, 60.0 })
        {
            var m = new SphereMesh();
            SphereGrid.LineRibbon(m, new[] { at, at + 1 }, new[] { 30.0, 30.0 }, false, 0.5, 1, 1, 0);
            Assert.True(m.VertexCount == 4 && m.Triangles.Count == 6, $"{m.VertexCount} vertices");
            var inner = SphereGrid.P(m, 0);
            var outer = SphereGrid.P(m, 1);
            double dot = inner.X * outer.X + inner.Y * outer.Y + inner.Z * outer.Z;
            Assert.InRange(Math.Acos(Math.Min(1, dot)) * 180 / Math.PI, 0.499, 0.501, $"half a degree of arc wide at {at}");
            double outerLon = Math.Atan2(outer.Z, outer.X) * 180 / Math.PI;
            Assert.True(outerLon < 30, $"left of north is west at {at}: {outerLon}");
        }
    }

    // ((Package 3) How many of a mesh's triangles face out (their normal away from the centre) and in.)
    private static (int Out, int In) Facing(SphereMesh m)
    {
        int outward = 0, inward = 0;
        for (int k = 0; k < m.Triangles.Count; k += 3)
        {
            var a = SphereGrid.P(m, m.Triangles[k]);
            var b = SphereGrid.P(m, m.Triangles[k + 1]);
            var c = SphereGrid.P(m, m.Triangles[k + 2]);
            double ux = b.X - a.X, uy = b.Y - a.Y, uz = b.Z - a.Z, vx = c.X - a.X, vy = c.Y - a.Y, vz = c.Z - a.Z;
            double cx = uy * vz - uz * vy, cy = uz * vx - ux * vz, cz = ux * vy - uy * vx;
            if (cx * (a.X + b.X + c.X) + cy * (a.Y + b.Y + c.Y) + cz * (a.Z + b.Z + c.Z) > 0)
                outward++;
            else
                inward++;
        }
        return (outward, inward);
    }

    // ((The glow folded on the inside of bends) A straight ribbon faces out on either side; a closed square faces out on its
    // outside; a 90-degree corner tighter than the width leaves no triangle facing in (a fold is held flat).
    public static void AttackedStretchesCounted()
    {
        // ((The re-score of package 3) Runs of attacked segments: 0 1 1 0 -1 0 1 -> three; none -> 0; all -> 1; a single point -> 0.
        int[] sides = { 0, 1, 1, 0, -1, 0, 1 };
        Assert.True(GlobePath.AttackedStretches(8, false, s => sides[s]) == 3, "three stretches");
        Assert.True(GlobePath.AttackedStretches(8, false, s => 0) == 0, "none attacked");
        Assert.True(GlobePath.AttackedStretches(8, false, s => 1) == 1, "one stretch the whole way");
        Assert.True(GlobePath.AttackedStretches(1, false, s => 1) == 0, "a point has no segment");
    }

    public static void LineRibbonNeverFolds()
    {
        foreach (int side in new[] { 1, -1 })
        {
            var m = new SphereMesh();
            SphereGrid.LineRibbon(m, new[] { 10.0, 11, 12 }, new[] { 40.0, 40, 40 }, false, 0.2, side, 1, 0);
            var (o, i) = Facing(m);
            Assert.True(o == 4 && i == 0, $"straight, side {side}: {o} out, {i} in");
        }
        var square = new SphereMesh();
        SphereGrid.LineRibbon(square, new[] { 0.0, 0, 2, 2 }, new[] { 0.0, 2, 2, 0 }, true, 0.1, -1, 1, 0);
        var (so, si) = Facing(square);
        Assert.True(so > 0 && si == 0, $"a closed square: {so} out, {si} in");
        foreach (int side in new[] { 1, -1 })
        {
            var corner = new SphereMesh();
            SphereGrid.LineRibbon(corner, new[] { 0.0, 0.0, 0.0, 0.05, 0.1, 0.15 }, new[] { 0.0, 0.05, 0.1, 0.1, 0.1, 0.1 }, false, 0.3, side, 1, 0);
            var (co, ci) = Facing(corner);
            Assert.True(ci == 0, $"a corner tighter than the width, side {side}: {ci} triangles facing in ({co} out)");
        }
    }

    // (Collapsed tracks drawn once: two lanes of one colour with no room either side give one leg; one capped left and one capped
    // right lie apart and are both kept; another colour on the same line is kept.)
    public static void CollapsedTracksDrawnOnce()
    {
        double[] lat = { 0, 0, 0 }, lon = { 100, 100.1, 100.2 }, way = { 1, 1, 1 }, still = { 0, 0, 0 }, none = { 0, 0, 0 };
        var a = LaneGeoTracks.OffsetFlagged(lat, lon, new[] { 1.0, 1, 1 }, way, still, none, none, 1);
        var b = LaneGeoTracks.OffsetFlagged(lat, lon, new[] { -1.0, -1, -1 }, way, still, none, none, 1);
        Assert.True(a.Collapsed.All(c => c) && b.Collapsed.All(c => c), "no room: collapsed");
        var pieces = LaneGeoTracks.DropShared(new[] { (a.Lat, a.Lon, a.Collapsed, 1u), (b.Lat, b.Lon, b.Collapsed, 1u) });
        Assert.True(pieces.Count == 1 && pieces[0].Stroke == 0, $"one lane's leg drawn: {pieces.Count} pieces");
        var other = LaneGeoTracks.DropShared(new[] { (a.Lat, a.Lon, a.Collapsed, 1u), (b.Lat, b.Lon, b.Collapsed, 2u) });
        Assert.True(other.Count == 2, "another colour kept");
        double[] room = { 0.3, 0.3, 0.3 };
        var left = LaneGeoTracks.OffsetFlagged(lat, lon, new[] { 1.0, 1, 1 }, way, still, room, room, 1);
        var right = LaneGeoTracks.OffsetFlagged(lat, lon, new[] { -1.0, -1, -1 }, way, still, room, room, 1);
        Assert.True(left.Collapsed.All(c => c) && right.Collapsed.All(c => c) && left.Lat[1] > 0 && right.Lat[1] < 0, "capped both ways, apart");
        var both = LaneGeoTracks.DropShared(new[] { (left.Lat, left.Lon, left.Collapsed, 1u), (right.Lat, right.Lon, right.Collapsed, 1u) });
        Assert.True(both.Count == 2, $"capped left and capped right both kept: {both.Count}");
        // (A stretch dropped in the middle splits the stroke: two pieces either side of it.)
        var mid = LaneGeoTracks.OffsetFlagged(new double[] { 0, 0, 0, 0, 0 }, new[] { 100, 100.05, 100.1, 100.2, 100.25 }, new[] { 1.0, 1, 1, 1, 1 },
                                              new[] { 1.0, 1, 1, 1, 1 }, new double[5], new[] { 5.0, 5, 0, 0, 5 }, new[] { 5.0, 5, 0, 0, 5 }, 1);
        var shared = (new double[] { mid.Lat[2], mid.Lat[3] }, new[] { mid.Lon[2], mid.Lon[3] }, new[] { true, true }, 1u);
        var split = LaneGeoTracks.DropShared(new[] { shared, (mid.Lat, mid.Lon, mid.Collapsed, 1u) });
        Assert.True(split.Count == 3 && split[1].Lat.Length == 3 && split[2].Lat.Length == 2, $"split round the shared leg: {split.Count} pieces");
    }

    // (The tracks' right-side cap; arrowheads on the right for attacker -1; spacing carried across an unattacked stretch; the
    // attacked length; thinning, beside and arrowheads across 180 degrees; the lanes' dash formula; the fades' settle-and-step rule.)
    public static void MoreEdgesOfThePaths()
    {
        double[] lat = { 31, 30, 29 }, lon = { 140, 140, 140 }, south = { -1, -1, -1 }, zero = { 0, 0, 0 };
        var (_, west) = LaneGeoTracks.Offset(lat, lon, new[] { -1.0, -1, -1 }, zero, south, new[] { 5.0, 5, 5 }, new[] { 0.4, 0.4, 0.4 }, 1);
        double want = 0.4 / 60 / Math.Cos(30 * Math.PI / 180);
        Assert.InRange(140 - west[1], want - 1e-6, want + 1e-6, "a southbound lane's -1 track capped at 0.4 nm to the west (its right)");
        var right = GlobePath.Arrowheads(new[] { 0.0, 0.0 }, new[] { 100.0, 101.0 }, false, s => -1, 10, 3, 2, 100);
        Assert.True(right.All(h => h.Lat[1] < 0), "attacker -1: tips south of an eastbound line");
        var gap = GlobePath.Arrowheads(new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 100.0, 100.25, 100.75, 101.0 }, false, s => s == 1 ? 0 : 1, 10, 3, 2, 100);
        // (5 and 15 nm along the first 15 nm; the 30 nm unattacked middle uses up the 10 nm left; 0 and 10 nm along the last 15, as the flat teeth.)
        Assert.True(gap.Count == 4 && gap.All(h => h.Segment != 1), $"spacing carried over the unattacked middle: {gap.Count} heads");
        Assert.InRange(GlobePath.AttackedNm(new[] { 0.0, 0.0, 0.0 }, new[] { 100.0, 101.0, 102.0 }, false, s => s == 0 ? 1 : 0), 59.9, 60.1, "attacked length");
        var (tLat, tLon) = GlobePath.Thin(new[] { 0.0, 0.0, 0.0 }, new[] { 179.5, 180.0, -179.5 }, 0.0005);
        Assert.True(tLat.Length == 2 && tLon[1] == -179.5, "thinned across 180: the middle on the course dropped");
        var (_, bLon) = GlobePath.Beside(new[] { 0.0, 1.0 }, new[] { 180.0, 180.0 }, 1, false);
        Assert.InRange(bLon[0], 180 - 1.0 / 60 - 1e-6, 180 - 1.0 / 60 + 1e-6, "beside on the date line");
        var over = GlobePath.Arrowheads(new[] { 0.0, 0.0 }, new[] { 179.5, -179.5 }, false, s => 1, 10, 3, 2, 100);
        Assert.True(over.Count == 6, $"arrowheads across 180: {over.Count}");
        // (The lanes' old dash formula (LaneGeoTracks.DashPx) gone with the globe's own look, GlobeLanes.)
        var settle = new ZoomSettle(0.25f, 0.2f);
        Assert.True(settle.Read(4.1f, 0, out bool first) == 4f && first, "the first zoom at once, stepped");
        Assert.True(settle.Read(5.3f, 0.1f, out bool moving) == 4f && !moving, "a zoom on the move not taken");
        Assert.True(settle.Read(5.3f, 0.35f, out bool still) == 5.25f && still, "taken once still 0.2 s, stepped");
        Assert.True(settle.Read(5.31f, 0.4f, out _) == 5.25f, "a new move restarts the wait");
    }
}
