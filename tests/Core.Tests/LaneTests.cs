using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework N1) The supply lanes: the network from the sea routes in the three playable
// campaigns, its trunks shared, the quality's drift, threats only from what the lane's side knows, the save, Atlantic 1972's trunks.
internal static class LaneTests
{
    private static readonly Dictionary<string, CampaignSim> Sims = new Dictionary<string, CampaignSim>();

    // A playable campaign at its start, with the game's own units (the snapshot of its year) so the airfields' reach is the real one;
    // the NavGrid as the game makes it (its straits carved).
    private static CampaignSim Campaign(string folder)
    {
        if (Sims.TryGetValue(folder, out CampaignSim sim))
            return sim;
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        var catalog = SnapshotCatalog.Load(definition.start.Year);
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        sim = new CampaignSim(StateFactory.Create(definition, catalog), nav, catalog);
        sim.Lanes.Update();
        return Sims[folder] = sim;
    }

    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap" };

    // Every base convoys sail for has its lane from its depot (or is listed as unreached, and why); each lane runs through segments of
    // about 100 nm, none of them longer than twice that (a stretch of its own is cut in equal pieces); the numbers printed.
    public static void EveryDestinationHasItsLane()
    {
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            LaneNetwork network = sim.Lanes.Network;
            CampaignState state = sim.State;
            foreach (SideDefinition side in state.Definition.sides)
            {
                foreach (BaseDefinition to in Supply.Destinations(state, side.id))
                {
                    BaseDefinition depot = Supply.SourceOf(state, to);
                    string key = depot?.id + ">" + to.id;
                    Assert.True(network.Lane(key) is SupplyLane lane && lane.SideId == side.id && lane.Segments.Count > 0
                                || network.Unreached.Any(u => u.ToId == to.id && u.SideId == side.id),
                                $"{folder}: {side.id} {key} has a lane or is reported");
                }
                List<LaneSegment> segments = network.SegmentsOf(side.id).ToList();
                List<LaneSegmentState> records = state.SeaLanes.Segments.Where(s => s.SideId == side.id).ToList();
                Console.WriteLine($"    {folder} {side.id}: {network.LanesOf(side.id).Count()} lanes, {segments.Count} segments, {segments.Count(s => s.Shared)} shared"
                                  + $" (most lanes through one: {segments.Select(s => s.Lanes.Count).DefaultIfEmpty(0).Max()}), longest {segments.Select(s => s.LengthNm).DefaultIfEmpty(0).Max():0} nm;"
                                  + $" at the start {records.Count(r => Lanes.ConditionOf(r.Quality) == LaneCondition.Secure)} secure, {records.Count(r => Lanes.ConditionOf(r.Quality) == LaneCondition.Contested)} contested,"
                                  + $" {records.Count(r => Lanes.ConditionOf(r.Quality) == LaneCondition.Interdicted)} interdicted");
                Console.WriteLine("      causes at the start: " + string.Join(", ", records.SelectMany(r => r.Causes).GroupBy(c => c.Kind).OrderBy(g => g.Key)
                    .Select(g => $"{g.Key} x{g.Count()} on {records.Count(r => r.Causes.Any(c => c.Kind == g.Key))} segments")));
                foreach (UnreachedLane u in network.Unreached.Where(u => u.SideId == side.id))
                    Console.WriteLine($"      unreached: {u}");
                Assert.True(segments.All(s => s.LengthNm <= 2 * LaneNetwork.SegmentNm + 2 * LaneNetwork.ShareNm), $"{folder}: no segment past 250 nm: "
                            + string.Join(", ", segments.Where(s => s.LengthNm > 250).Select(s => $"{s.Id} {s.LengthNm:0}")));
                Assert.True(records.Count == segments.Count && records.All(r => network.Segment(r.Id) != null), $"{folder}: a record for each segment");
            }
            Assert.True(network.Unreached.Count <= 2, $"{folder}: at most a couple unreached: " + string.Join("; ", network.Unreached));
        }
    }

    // The trunks: where several lanes run through the same water they share a segment, at the chokepoints too (Tsushima for the Allies'
    // lanes to Chinhae and Sasebo in Red Tide, La Pérouse for the Soviets' to Kamchatka and Magadan in both; in Atlantic 1972 the approaches west of
    // Scotland on NATO's two transatlantic trunks to Faslane, and the Soviets' way out of the Kola).
    public static void TrunksAreShared()
    {
        void SharedNear(string folder, string side, double lat, double lon, double nm, string what)
        {
            CampaignSim sim = Campaign(folder);
            var p = new GeoPoint(lat, lon);
            List<LaneSegment> near = sim.Lanes.Network.SegmentsOf(side).Where(s => s.DistanceNm(p) <= nm).ToList();
            Assert.True(near.Any(s => s.Shared), $"{folder} {what}: a shared segment within {nm} nm, of "
                        + string.Join(", ", near.Select(s => $"{s.Id} ({s.Lanes.Count})")));
        }
        // ((1.0.1 package 7) With the Kanmon Strait open, the Allies' lanes from Yokosuka to Chinhae and Sasebo run through it and share their way
        // there, no longer round the south of Kyushu to Tsushima.)
        SharedNear("pacific_1985_red_tide", "blue", 33.95, 130.9, 60, "Kanmon");
        SharedNear("east_asia_1985", "red", 45.7, 142.0, 60, "La Pérouse");
        SharedNear("pacific_1985_red_tide", "red", 45.7, 142.0, 60, "La Pérouse");
        SharedNear("atlantic_1972_hold_the_gap", "blue", 55.8, -6.5, 80, "the approaches to Faslane");
        SharedNear("atlantic_1972_hold_the_gap", "red", 70.5, 32.0, 80, "off the Kola");
        CampaignSim gap = Campaign("atlantic_1972_hold_the_gap");
        // ((F18) Halifax no longer a depot: a port fed from Norfolk, whose lane there shares the first stretch of Norfolk's trunk
        // to Faslane, now the only one.)
        SupplyLane norfolk = gap.Lanes.Network.Lane("norfolk>faslane"), halifax = gap.Lanes.Network.Lane("norfolk>halifax");
        Assert.True(gap.Lanes.Network.Lane("halifax>faslane") == null && halifax != null && !halifax.TopUp, "Halifax supplied from Norfolk, no trunk of its own");
        Assert.True(norfolk.Segments.Intersect(halifax.Segments).Any(), "Norfolk's lanes to Halifax and Faslane share their first stretch");
    }

    // (F11: lanes never over land; the Halifax lanes crossed Nova Scotia and Newfoundland) Every leg of every segment's line,
    // as the map draws it (straight between its points), over water, but where it leaves or reaches its lane's port (within EndNm of it: a
    // port is on land) and a step of the routes' own grid through a strait's mixed cell (GridStepNm at most: the A*'s neighbouring cell
    // centres in a narrow channel, Fehmarn, Guldborgsund, the Pearl River; the ships sail them too). Before: Faslane–Lisbon over Ireland and
    // Faslane–Reykjavik over Kintyre (samples on the great circle off the checked leg), Norfolk–Naples over Spain, and joins to a trunk
    // across Nova Scotia and Cape Breton (Halifax–Sisimiut), the Kola and Shanghai's Yangtze mouth.
    public static void LanesStayAtSea()
    {
        const double EndNm = 12, GridStepNm = 7.5;
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            NavGrid nav = sim.Nav;
            int steps = 0;
            var over = new List<string>();
            foreach (LaneSegment segment in sim.Lanes.Network.Segments)
            {
                List<GeoPoint> ends = segment.Lanes.SelectMany(l => new[] { l.FromId, l.ToId }).Distinct().Select(id => sim.State.Position(sim.State.Base(id))).ToList();
                bool NearEnd(GeoPoint p) => ends.Any(e => GeoPoint.DistanceNm(p, e) < EndNm);
                for (int k = 1; k < segment.Points.Count; k++)
                {
                    GeoPoint a = segment.Points[k - 1], b = segment.Points[k];
                    if (NearEnd(a) || NearEnd(b) || nav.LineOfSight(a, b, c => !nav.IsWater(c)))
                        continue;
                    if (GeoPoint.DistanceNm(a, b) <= GridStepNm)
                        steps++;
                    else
                        over.Add($"{segment.Id} {a.Lat:0.00},{a.Lon:0.00} -> {b.Lat:0.00},{b.Lon:0.00} ({GeoPoint.DistanceNm(a, b):0} nm)");
                }
            }
            // (A join that found no trunk sample over water within LaneNetwork.JoinNm leaves a gap on the map: counted, none.)
            int gaps = sim.Lanes.Network.JoinGaps;
            Console.WriteLine($"    {folder}: {over.Count} legs over land, {steps} grid steps through a strait's mixed cells, {gaps} joins left open");
            Assert.True(over.Count == 0, $"{folder}: legs over land: " + string.Join("; ", over.Take(10)));
            Assert.True(gaps == 0, $"{folder}: {gaps} joins to a trunk left open");
            Assert.True(steps <= 20, $"{folder}: {steps} grid steps touching land (a few straits' only)");
        }
    }

    // (F11: lanes natural and curvy, not robotic) A route's corners rounded (LaneNetwork.Rounded): a right angle in open
    // water becomes a curve, no turn left of more than 10°, its ends kept, within RoundCutNm of the corner; where no chord is over water the
    // route is kept as it is. In the campaigns, most of the routes' sharp turns (over 30°) are gone; the network is drawn in a few seconds.
    public static void LanesAreRounded()
    {
        // (Legs under half a mile have no heading worth the name: the routes' doubled points.)
        static double Turn(GeoPoint a, GeoPoint b, GeoPoint c)
        {
            if (GeoPoint.DistanceNm(a, b) < 0.5 || GeoPoint.DistanceNm(b, c) < 0.5)
                return 0;
            double t = Math.Abs(GeoPoint.BearingDeg(b, c) - GeoPoint.BearingDeg(a, b)) % 360;
            return t > 180 ? 360 - t : t;
        }
        static double MaxTurn(List<GeoPoint> line) => Enumerable.Range(1, Math.Max(0, line.Count - 2)).Select(i => Turn(line[i - 1], line[i], line[i + 1])).DefaultIfEmpty(0).Max();
        var corner = new List<GeoPoint> { new GeoPoint(10, 150), new GeoPoint(10, 155), new GeoPoint(15, 155) };
        List<GeoPoint> round = LaneNetwork.Rounded(corner, (a, b) => true);
        Assert.True(MaxTurn(round) < 10 && round.Count > 10, $"a right angle rounded: {round.Count} points, the sharpest turn {MaxTurn(round):0}°");
        Assert.True(round[0].Equals(corner[0]) && round[round.Count - 1].Equals(corner[2]), "its ends kept");
        double off = round.Min(p => GeoPoint.DistanceNm(p, corner[1]));
        Assert.True(off > 1 && off < LaneNetwork.RoundCutNm, $"the curve passes {off:0} nm inside the corner, within the cut");
        List<GeoPoint> kept = LaneNetwork.Rounded(corner, (a, b) => false);
        Assert.True(kept.Count == 3 && kept.Zip(corner, (a, b) => a.Equals(b)).All(x => x), "no chord over water: the route kept");
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            int before = 0, after = 0;
            foreach (SupplyLane lane in sim.Lanes.Network.Lanes)
            {
                List<GeoPoint> route = sim.Nav.FindPath(sim.State.Position(sim.State.Base(lane.FromId)), sim.State.Position(sim.State.Base(lane.ToId)));
                before += Enumerable.Range(1, route.Count - 2).Count(i => Turn(route[i - 1], route[i], route[i + 1]) > 30);
                after += Enumerable.Range(1, lane.Route.Count - 2).Count(i => Turn(lane.Route[i - 1], lane.Route[i], lane.Route[i + 1]) > 30);
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            LaneNetwork.Build(sim.State, sim.Nav);
            Console.WriteLine($"    {folder}: turns over 30° {before} in the routes, {after} drawn; the network drawn in {watch.ElapsedMilliseconds} ms");
            Assert.True(after <= before / 4, $"{folder}: most sharp turns rounded ({before} -> {after})");
        }
    }

    // The same campaign draws the same network: the same segments, ids and lines (so a save finds its records again).
    public static void TheNetworkIsTheSameEachTime()
    {
        CampaignSim sim = Campaign("atlantic_1972_hold_the_gap");
        LaneNetwork again = LaneNetwork.Build(sim.State, sim.Nav);
        LaneNetwork first = sim.Lanes.Network;
        Assert.True(again.Segments.Count == first.Segments.Count && again.Segments.Zip(first.Segments, (a, b) =>
                        a.Id == b.Id && a.Points.Count == b.Points.Count && a.Lanes.Select(l => l.Key).SequenceEqual(b.Lanes.Select(l => l.Key))).All(x => x),
                    "the same segments");
        Assert.True(again.Signature == first.Signature, "the same lanes");
    }

    // Atlantic 1972's transatlantic trunks: Norfolk tops up Faslane and Naples (F18: Norfolk alone, Halifax no longer
    // a depot), from campaign.json's "topsUp", drawn as lanes; one named on a base that isn't a depot, or naming another side's depot, is
    // refused at load.
    public static void AtlanticTopsUpEurope()
    {
        CampaignSim gap = Campaign("atlantic_1972_hold_the_gap");
        CampaignDefinition definition = gap.State.Definition;
        // ((Rework F3b) Norfolk the only depot: no top-ups any more; its trunks to Faslane and Naples, fleet bases, cross the ocean.)
        Assert.True(definition.bases.All(b => (b.topsUp?.Count ?? 0) == 0) && !definition.Base("halifax").depot && !definition.Base("faslane").depot,
                    "no top-ups; Halifax and Faslane no depots");
        foreach (string key in new[] { "norfolk>faslane", "norfolk>naples" })
            Assert.True(gap.Lanes.Network.Lane(key) is SupplyLane lane && lane.Trunk && lane.LengthNm > 2000 && lane.Segments.Count >= 10, $"{key} drawn across the ocean");
        Assert.True(gap.Lanes.Network.Lanes.Count(l => l.TopUp) == 0, "no top-up");

        string text = TestPaths.CampaignForACopy("atlantic_1972_hold_the_gap");
        string folder = Path.Combine(Path.GetTempPath(), "dcm_lanes_topsup");
        Directory.CreateDirectory(folder);
        void Refused(string from, string to, string why)
        {
            Assert.True(text.Contains(from), $"the campaign has {from}");
            string bad = Path.Combine(folder, "campaign.json");
            File.WriteAllText(bad, text.Replace(from, to));
            try
            {
                CampaignDefinition.Load(bad);
                Assert.True(false, $"{why}: loaded");
            }
            catch (InvalidDataException e)
            {
                Assert.True(e.Message.Contains("topsUp"), $"{why}: {e.Message}");
            }
        }
        // ((Rework F3b) Norfolk given a "topsUp" to try the rule.)
        const string Norfolk = "\"convoys\": 20,";
        Refused(Norfolk, Norfolk + " \"topsUp\": [\"severodvinsk\"],", "the enemy's depot");
        Refused(Norfolk, Norfolk + " \"topsUp\": [\"rosyth\"],", "not a depot");
        Refused(Norfolk, Norfolk + " \"topsUp\": [\"norfolk\"],", "itself");
        Refused("\"id\": \"rosyth\", \"name\": \"Rosyth\",", "\"id\": \"rosyth\", \"name\": \"Rosyth\", \"topsUp\": [\"faslane\"],", "on a base that isn't a depot");
    }

    // --- Tracks (0.25.1 TEST G3) ----------------------------------------------------------------------------

    // (0.25.1 TEST G3: lanes side by side like railway tracks) A made-up trunk east from a depot at 0°N 0°E: A runs on to
    // 3°E, B turns north (left) at 2°E, C south (right) at 1°E; the trunk's middle segment laid west (its points against the way). On the
    // first segment the order is C, A, B from right to left, on the second A, B, whichever way its points run; B's own line pulled onto the
    // trunk's while on it, its own far from it; its offset moving over gently, never a jump.
    public static void TracksKeepTheirSide()
    {
        const double Step = 1 / 12.0;
        static List<GeoPoint> Line(double lat0, double lon0, double lat1, double lon1)
        {
            int steps = (int)Math.Round(Math.Max(Math.Abs(lat1 - lat0), Math.Abs(lon1 - lon0)) / Step);
            return Enumerable.Range(0, steps + 1).Select(k => new GeoPoint(lat0 + (lat1 - lat0) * k / steps, lon0 + (lon1 - lon0) * k / steps)).ToList();
        }
        static LaneSegment Segment(string id, IEnumerable<GeoPoint> points)
        {
            var segment = new LaneSegment { Id = id, SideId = "blue" };
            segment.Points.AddRange(points);
            segment.Finish();
            return segment;
        }
        static SupplyLane Lane(string key, List<GeoPoint> samples, Func<int, LaneSegment> on, params LaneSegment[] own)
        {
            var lane = new SupplyLane { Key = key, SideId = "blue", Name = key, Samples = samples, OwnSegments = own.ToList() };
            lane.SampleOn = Enumerable.Range(0, samples.Count).Select(on).ToArray();
            foreach (LaneSegment segment in lane.SampleOn.Distinct())
            {
                lane.Segments.Add(segment);
                segment.Lanes.Add(lane);
            }
            return lane;
        }
        List<GeoPoint> a = Line(0, 0, 0, 3);
        LaneSegment s1 = Segment("s1", a.Take(13)), s2 = Segment("s2", a.Skip(12).Take(13).Reverse()), s3 = Segment("s3", a.Skip(24));
        List<GeoPoint> b = Line(0.05, 0, 0.05, 2).Concat(Line(0.05, 2, 1.05, 2).Skip(1)).ToList();
        List<GeoPoint> c = Line(-0.05, 0, -0.05, 1).Concat(Line(-0.05, 1, -1.05, 1).Skip(1)).ToList();
        LaneSegment sb = Segment("sb", b.Skip(24)), sc = Segment("sc", c.Skip(12));
        var network = new LaneNetwork();
        SupplyLane laneA = Lane("depot>a", a, i => i <= 12 ? s1 : i <= 24 ? s2 : s3, s1, s2, s3);
        SupplyLane laneB = Lane("depot>b", b, i => i <= 12 ? s1 : i <= 24 ? s2 : sb, sb);
        SupplyLane laneC = Lane("depot>c", c, i => i <= 12 ? s1 : sc, sc);
        network.Lanes.AddRange(new[] { laneA, laneB, laneC });
        network.Segments.AddRange(new[] { s1, s2, s3, sb, sc });
        LaneTracks.Make(network);
        string Order(LaneSegment s) => string.Join(",", s.TrackOrder.Select(l => l.Key.Substring(6)));
        Assert.True(Order(s1) == "c,a,b", $"the first segment right to left c,a,b: {Order(s1)}");
        // (Its points run west: north, B's side, is their right.)
        Assert.True(Order(s2) == "b,a", $"the second (laid west) right to left along its points b,a: {Order(s2)}");
        Assert.True(laneB.Track.Runs.First(r => r.Segment == s2).Way == -1 && laneA.Track.Runs.First(r => r.Segment == s1).Way == 1, "the ways along the segments");
        Assert.InRange(laneB.Track.Offsets[6], 0.99, 1.01, "B on the first segment, a track left of the middle");
        Assert.InRange(laneA.Track.Offsets[6], -0.01, 0.01, "A in the middle");
        Assert.InRange(laneC.Track.Offsets[6], -1.01, -0.99, "C a track right");
        Assert.InRange(laneB.Track.Offsets[18], 0.49, 0.51, "B on the second, half a track left (north) of its way");
        Assert.InRange(laneA.Track.Offsets[18], -0.51, -0.49, "A half a track right");
        Assert.InRange(laneB.Track.Points[6].Lat, -0.001, 0.001, "B's line on the trunk's");
        Assert.InRange(laneB.Track.Points[b.Count - 1].Lat, 1.049, 1.051, "B's own far from it");
        foreach (SupplyLane lane in network.Lanes)
        {
            double jump = Enumerable.Range(1, lane.Track.Offsets.Length - 1).Max(i => Math.Abs(lane.Track.Offsets[i] - lane.Track.Offsets[i - 1]));
            double step = Enumerable.Range(1, lane.Track.Points.Count - 1).Max(i => GeoPoint.DistanceNm(lane.Track.Points[i - 1], lane.Track.Points[i]));
            Assert.True(jump <= 0.3, $"{lane.Key}: its offset moves over gently ({jump:0.00} of a track at most between samples)");
            Assert.True(step <= 6, $"{lane.Key}: its line has no jump ({step:0.0} nm the longest step)");
        }
    }

    // (0.25.1 TEST G3) The tracks in the three playable campaigns: every lane its own; on each shared segment every lane through it a slot
    // of its own; two lanes along a stretch they share keep the same side of each other on every segment of it (their tracks never cross
    // on it); no jump on a line; its legs over water as the segments' (but at its ports, and a strait's grid step).
    public static void TracksStaySideBySide()
    {
        const double EndNm = 12, GridStepNm = 7.5;
        foreach (string folder in Playable)
        {
            CampaignSim sim = Campaign(folder);
            LaneNetwork network = sim.Lanes.Network;
            NavGrid nav = sim.Nav;
            int swaps = 0, pairs = 0, over = 0, steps = 0;
            double longest = 0;
            string where = "";
            var overAt = new List<string>();
            var stepAt = new List<string>();
            // (The segments' own grid steps, once for each lane drawn through them: what the tracks may touch as well.)
            int segmentSteps = 0;
            foreach (LaneSegment segment in network.Segments)
                for (int k = 1; k < segment.Points.Count; k++)
                    if (GeoPoint.DistanceNm(segment.Points[k - 1], segment.Points[k]) <= GridStepNm && !nav.LineOfSight(segment.Points[k - 1], segment.Points[k], c => !nav.IsWater(c)))
                        segmentSteps += segment.Lanes.Count;
            var swapped = new List<string>();
            foreach (SupplyLane lane in network.Lanes)
            {
                LaneTrack track = lane.Track;
                Assert.True(track != null && track.Points.Count == lane.Samples.Count && track.Offsets.All(o => !double.IsNaN(o)), $"{folder} {lane.Key}: its track");
                GeoPoint from = sim.State.Position(sim.State.Base(lane.FromId)), to = sim.State.Position(sim.State.Base(lane.ToId));
                for (int i = 1; i < track.Points.Count; i++)
                {
                    GeoPoint p = track.Points[i - 1], q = track.Points[i];
                    if (GeoPoint.DistanceNm(p, q) > longest)
                    {
                        longest = GeoPoint.DistanceNm(p, q);
                        where = $"{lane.Key} #{i}/{track.Points.Count} on {track.On[i - 1].Id} -> {track.On[i].Id}, samples {GeoPoint.DistanceNm(lane.Samples[i - 1], lane.Samples[i]):0.0} nm apart, at {q.Lat:0.00},{q.Lon:0.00}";
                    }
                    if (new[] { p, q }.Any(x => GeoPoint.DistanceNm(x, from) < EndNm || GeoPoint.DistanceNm(x, to) < EndNm) || nav.LineOfSight(p, q, c => !nav.IsWater(c)))
                        continue;
                    if (GeoPoint.DistanceNm(p, q) <= GridStepNm)
                    {
                        steps++;
                        stepAt.Add($"{lane.Key} #{i} {p.Lat:0.00},{p.Lon:0.00}");
                    }
                    else
                    {
                        over++;
                        overAt.Add($"{lane.Key} #{i} {p.Lat:0.00},{p.Lon:0.00} -> {q.Lat:0.00},{q.Lon:0.00}");
                    }
                }
            }
            foreach (LaneSegment segment in network.Segments)
                Assert.True(segment.TrackOrder != null && segment.TrackOrder.Count == segment.Lanes.Count && segment.TrackOrder.Distinct().Count() == segment.Lanes.Count,
                            $"{folder} {segment.Id}: a slot for each lane through it");
            // (Each pair along each stretch they share: the sign of their slots' difference, along the first's way, on each segment of it.)
            double Slot(LaneSegment s, SupplyLane l) => s.TrackOrder.IndexOf(l) - (s.TrackOrder.Count - 1) / 2.0;
            foreach (SupplyLane x in network.Lanes)
                foreach (SupplyLane y in network.Lanes.Where(l => l.SideId == x.SideId && string.CompareOrdinal(l.Key, x.Key) > 0))
                {
                    int last = 0, lastRun = -2;
                    foreach (var (run, k) in x.Track.Runs.Select((r, k) => (r, k)))
                    {
                        if (!run.Segment.Lanes.Contains(y))
                            continue;
                        int side = Math.Sign((Slot(run.Segment, x) - Slot(run.Segment, y)) * run.Way);
                        if (k == lastRun + 1 && last != 0 && side != last)
                        {
                            swaps++;
                            swapped.Add($"{x.Key}/{y.Key} at {run.Segment.Id}");
                        }
                        pairs++;
                        (last, lastRun) = (side, k);
                    }
                }
            // (The map's lines: one per run of a lane through a segment, or one per stretch of a lane's runs in the same state
            // (as drawn: LaneLayer), at the start.)
            int runs = network.Lanes.Sum(l => l.Track.Runs.Count);
            int stretches = network.Lanes.Sum(l => l.Track.Runs.Select((r, k) => k == 0 || Lanes.ConditionOf(sim.Lanes.StateOf(r.Segment)?.Quality ?? 100)
                                                                       != Lanes.ConditionOf(sim.Lanes.StateOf(l.Track.Runs[k - 1].Segment)?.Quality ?? 100)).Count(x => x));
            Console.WriteLine($"    {folder}: {network.Lanes.Count} tracks, {pairs} pairs' shared segments, {swaps} swapped sides along a stretch; "
                              + $"lines {network.Segments.Count} one per segment (before G3), {runs} one per run, {stretches} one per state's stretch; {over} legs over land, {steps} grid steps (the segments' {segmentSteps}); the longest step {longest:0.0} nm ({where})");
            Assert.True(swaps == 0, $"{folder}: tracks change sides along a shared stretch: " + string.Join("; ", swapped.Take(8)));
            Assert.True(over == 0, $"{folder}: {over} track legs over land: " + string.Join("; ", overAt.Take(8)));
            Assert.True(steps <= segmentSteps + 20, $"{folder}: {steps} track steps touching land (the segments' {segmentSteps}, a few straits' only): " + string.Join("; ", stepAt.Take(12)));
            Assert.True(longest <= 1.5 * LaneNetwork.SampleNm, $"{folder}: no kink on a track ({longest:0.0} nm: {where})");
        }
    }

    // ((0.25.1 TEST 3, "look at Faslane": its 14 lanes fanned 2 nm apart over Arran, Bute and Kintyre) Each track's room either side
    // (LaneTracks.Room): none on land (the Gare Loch is land at the heightmap's 0.05°: Faslane's lanes leave it as one line); a track moved
    // across by its offset (1 nm a track, the map's TrackGapNm, at most) and capped by its room never lands on land; in open water no cap.
    public static void TracksKeepToTheWater()
    {
        const double GapNm = 1;
        CampaignSim sim = Campaign("atlantic_1972_hold_the_gap");
        NavGrid nav = sim.Nav;
        int points = 0, capped = 0, onLand = 0;
        var wet = new List<string>();
        foreach (SupplyLane lane in sim.Lanes.Network.Lanes)
        {
            LaneTrack track = lane.Track;
            int n = track.Points.Count;
            Assert.True(track.RoomLeft?.Length == n && track.RoomRight?.Length == n, $"{lane.Key}: its rooms");
            for (int i = 0; i < n; i++)
            {
                GeoPoint p = track.Points[i];
                points++;
                if (!nav.IsWater(p))
                {
                    onLand++;
                    if (track.RoomLeft[i] != 0 || track.RoomRight[i] != 0)
                        wet.Add($"{lane.Key} #{i} on land at {p.Lat:0.00},{p.Lon:0.00} has room {track.RoomLeft[i]:0.0}/{track.RoomRight[i]:0.0}");
                    continue;
                }
                double nm = track.Offsets[i] * GapNm;
                double cappedNm = Math.Max(-track.RoomRight[i], Math.Min(track.RoomLeft[i], nm));
                if (Math.Abs(cappedNm - nm) > 1e-9)
                    capped++;
                if (Math.Abs(cappedNm) < 1e-9)
                    continue;
                // (Left of the way from the point before to the point after.)
                GeoPoint a = track.Points[Math.Max(0, i - 1)], b = track.Points[Math.Min(n - 1, i + 1)];
                double cos = Math.Cos(p.Lat * Math.PI / 180);
                double ex = GeoPoint.Lon180(b.Lon - a.Lon) * 60 * cos, ny = (b.Lat - a.Lat) * 60, length = Math.Sqrt(ex * ex + ny * ny);
                if (length < 1e-9)
                    continue;
                var moved = new GeoPoint(p.Lat + (ex / length) * cappedNm / 60, p.Lon + (-ny / length) * cappedNm / (60 * cos));
                if (!nav.IsWater(moved))
                    wet.Add($"{lane.Key} #{i} moved {cappedNm:0.0} nm onto land at {moved.Lat:0.00},{moved.Lon:0.00}");
            }
        }
        foreach (SupplyLane lane in sim.Lanes.Network.Lanes.Where(l => l.FromId == "faslane"))
            Assert.True(lane.Track.RoomLeft[0] == 0 && lane.Track.RoomRight[0] == 0, $"{lane.Key}: no room at Faslane itself (on land)");
        Console.WriteLine($"    atlantic_1972_hold_the_gap: {points} track points, {onLand} on land (no room), {capped} capped by the water beside them");
        Assert.True(wet.Count == 0, $"{wet.Count} tracks over land: " + string.Join("; ", wet.Take(8)));
        Assert.True(capped < points / 4, $"most of the tracks in open water, uncapped ({capped} of {points} capped)");
    }

    // --- Quality ------------------------------------------------------------------------------------------

    // A sim of the test campaign, the fog as asked, its lanes weighed once (every segment at its target). `quiet`: no aircraft and no
    // group at sea (no airfield's reach, no group in a corridor: the tests place their own).
    // (Pacific 1985 itself, with the tests' plain catalogue: the frozen test campaign is from before depots.)
    private static NavGrid _pacificNav;

    private static CampaignSim Fixture(bool fog, bool quiet = true)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        definition.fogOfWar = fog;
        _pacificNav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = new FixedCatalog();
        var sim = new CampaignSim(StateFactory.Create(definition, catalog), _pacificNav, catalog);
        if (quiet)
        {
            sim.State.Squadrons.Clear();
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
        }
        sim.Lanes.Update();
        return sim;
    }

    // A blue segment nothing threatens nor protects (its target 100), and its record.
    private static (LaneSegment Segment, LaneSegmentState Record) Quiet(CampaignSim sim)
    {
        foreach (LaneSegment segment in sim.Lanes.Network.SegmentsOf("blue").Where(s => s.LengthNm >= 60))
        {
            LaneSegmentState record = sim.Lanes.StateOf(segment);
            if (record.Causes.Count == 0 && record.Quality == 100)
                return (segment, record);
        }
        throw new Exception("no quiet blue segment");
    }

    private static TaskForce Boat(CampaignSim sim, GeoPoint at, string side = "red", string unit = "test_ssn")
    {
        var boat = new TaskForce { Id = sim.State.NextId(), Name = "Test boat", SideId = side, Position = at };
        boat.Ships.Add(new Hull { Id = sim.State.NextShipId(), UnitIni = unit, Name = "Test" });
        sim.State.TaskForces.Add(boat);
        return boat;
    }

    private static void Hours(CampaignSim sim, int hours)
    {
        sim.State.Now = sim.State.Now.AddHours(hours);
        sim.Lanes.Update();
    }

    // An enemy submarine known in the corridor: target 70, the quality drifting down 4 points an hour (96, 92 ... 72, 70, held);
    // gone, it drifts back up at the same pace (leaving doesn't reset it); a surface group as well: 30; a Cover lane order cancels up to
    // 50 of it (80); covered with the sub alone, all 30 (100).
    public static void QualityDriftsFourPointsAnHour()
    {
        CampaignSim sim = Fixture(fog: false);
        var (segment, record) = Quiet(sim);
        TaskForce boat = Boat(sim, segment.Mid);
        Hours(sim, 1);
        Assert.True(record.Target == 70 && record.Quality == 96, $"an hour on: target {record.Target}, quality {record.Quality}");
        Assert.True(record.Causes.Single().Kind == LaneCauseKind.Submarine && record.Causes.Single().Points == -30, "its cause: the submarine, -30");
        Hours(sim, 5);
        Assert.True(record.Quality == 76, $"six hours: {record.Quality}");
        Hours(sim, 3);
        Assert.True(record.Quality == 70 && Lanes.ConditionOf(record.Quality) == LaneCondition.Secure, $"held at its target: {record.Quality}");
        sim.State.TaskForces.Remove(boat);
        Hours(sim, 2);
        Assert.True(record.Quality == 78 && record.Target == 100 && record.Causes.Count == 0, $"gone: back up 8 in two hours, {record.Quality}");

        Boat(sim, segment.Mid);
        TaskForce group = Boat(sim, segment.Mid, unit: "test_ffg");
        Hours(sim, 1);
        Assert.True(record.Target == 30, $"a sub and a surface group: {record.Target}");
        sim.Lanes.Cover(segment.Id, true);
        Hours(sim, 1);
        Assert.True(record.Target == 80 && record.Causes.Any(c => c.Kind == LaneCauseKind.Cover && c.Points == 50), $"covered: 50 of 70 cancelled, {record.Target}");
        sim.State.TaskForces.Remove(group);
        Hours(sim, 1);
        Assert.True(record.Target == 100 && record.Causes.Single(c => c.Kind == LaneCauseKind.Cover).Points == 30, $"covered, the sub alone: all 30 cancelled, {record.Target}");
        sim.Lanes.Cover(segment.Id, false);
        Hours(sim, 1);
        Assert.True(record.Target == 70 && !sim.Lanes.IsCovered(segment.Id), "uncovered");
        Assert.True(Lanes.ConditionOf(29.9) == LaneCondition.Interdicted && Lanes.ConditionOf(30) == LaneCondition.Contested && Lanes.ConditionOf(69.9) == LaneCondition.Contested,
                    "the states' edges: interdicted below 30, secure at 70");
    }

    // A friendly warship group in the corridor +10; merchants sunk there -5 each for 7 days, then forgotten.
    public static void EscortsAndSinkings()
    {
        CampaignSim sim = Fixture(fog: false);
        var (segment, record) = Quiet(sim);
        Boat(sim, segment.Mid);
        Boat(sim, segment.Mid, side: "blue", unit: "test_ffg");
        sim.Lanes.RecordSinking("blue", segment.Mid, sim.State.Now, merchants: 2);
        Hours(sim, 1);
        Assert.True(record.Causes.Any(c => c.Kind == LaneCauseKind.Escort && c.Points == 10), "our group: +10");
        Assert.True(record.Causes.Single(c => c.Kind == LaneCauseKind.Sinking).Points == -10, "two merchants sunk: -10");
        Assert.True(record.Target == 100 - 30 - 10 + 10, $"target {record.Target}");
        Assert.True(sim.Lanes.RecentSinkings().Count() == 1, "the map's cross");
        Hours(sim, 24 * 8);
        Assert.True(!record.Causes.Any(c => c.Kind == LaneCauseKind.Sinking) && sim.State.SeaLanes.Sinkings.Count == 0, "a week on: forgotten");
    }

    // (No cheating) Under the fog a lane's side counts only what it knows: an enemy submarine unseen counts nothing; its contact, fresh,
    // -30; the same contact four hours old on the map (24 h of the map's time, RouteDanger.KnownHours) no longer. The enemy's airfields
    // by their places alone. And the player sees an enemy lane's causes only as far as he knows them (Lanes.FogSafe).
    public static void ThreatsOnlyFromWhatTheSideKnows()
    {
        CampaignSim sim = Fixture(fog: true);
        var (segment, record) = Quiet(sim);
        TaskForce boat = Boat(sim, segment.Mid);
        Hours(sim, 1);
        Assert.True(record.Target == 100, $"unseen: nothing, {record.Target}");
        var contact = new Contact { MoverId = boat.Id, Kind = ContactKind.Submarine, Position = segment.Mid, LastSeen = sim.State.Now, Count = 1 };
        sim.State.IntelOf("blue").Contacts[boat.Id] = contact;
        Hours(sim, 1);
        Assert.True(record.Target == 70, $"its contact: {record.Target}");
        // (Its age on the map's time: the ships' factor, MapScale.ShipFactor, counts each hour several times.)
        contact.LastSeen = sim.State.Now.AddHours(-(DynamicCampaignMod.Core.AI.RouteDanger.KnownHours / Contact.MapFactor(ContactKind.Submarine) + 0.1));
        Hours(sim, 1);
        Assert.True(record.Target == 100, $"its contact too old: {record.Target}");

        // The enemy's airfields: within 200 nm of a field, -20 in all however many (one cause, naming the nearest), under the
        // fog as without it (their places are known: nothing based there is looked at).
        CampaignSim flying = Fixture(fog: true, quiet: false);
        List<LaneSegmentState> near = flying.State.SeaLanes.Segments.Where(r => r.Causes.Any(c => c.Kind == LaneCauseKind.Airfield)).ToList();
        Assert.True(near.Count > 0, "some segments near an enemy airfield");
        Assert.True(near.All(r => r.Causes.Count(c => c.Kind == LaneCauseKind.Airfield) == 1 && r.Causes.Single(c => c.Kind == LaneCauseKind.Airfield).Points == -20),
                    "one airfield cause on each, -20 in all");
        Assert.True(Campaign("atlantic_1972_hold_the_gap").State.SeaLanes.Segments.Any(r => r.Causes.Count(c => c.Kind == LaneCauseKind.Airfield) == 1
                    && r.Causes.Any(c => c.Kind == LaneCauseKind.Airfield && c.Points == -20 && c.Text.Contains("other enemy airfield"))), "some under several fields (Atlantic 1972), still -20");
        foreach (LaneSegmentState r in near)
        {
            LaneCause cause = r.Causes.Single(c => c.Kind == LaneCauseKind.Airfield);
            BaseDefinition field = flying.State.Definition.bases.Where(b => b.kind == BaseKind.AirBase && cause.Text.StartsWith($"Within 200 nm of {b.name}"))
                .OrderByDescending(b => b.name.Length).First();
            Assert.True(flying.State.OwnerOf(field.id) != r.SideId && flying.Lanes.Network.Segment(r.Id).DistanceNm(flying.State.Position(field)) <= Lanes.AirfieldReachNm,
                        $"{r.Id}: {cause.Text}: an enemy field within 200 nm");
        }
        CampaignSim open = Fixture(fog: false, quiet: false);
        Assert.True(open.State.SeaLanes.Segments.Count(r => r.Causes.Any(c => c.Kind == LaneCauseKind.Airfield)) == near.Count, "the same without the fog");

        // The player (blue) on a red segment: none of red's contacts of blue's groups, nor red's own groups there.
        LaneSegment red = sim.Lanes.Network.SegmentsOf("red").First(s => s.LengthNm >= 60);
        LaneSegmentState redRecord = sim.Lanes.StateOf(red);
        TaskForce ours = Boat(sim, red.Mid, side: "blue", unit: "test_ssn");
        sim.State.IntelOf("red").Contacts[ours.Id] = new Contact { MoverId = ours.Id, Kind = ContactKind.Submarine, Position = red.Mid, LastSeen = sim.State.Now, Count = 1 };
        Boat(sim, red.Mid, side: "red", unit: "test_ffg");
        sim.Lanes.RecordSinking("red", red.Mid, sim.State.Now);
        Hours(sim, 1);
        Assert.True(redRecord.Causes.Any(c => c.Kind == LaneCauseKind.Submarine) && redRecord.Causes.Any(c => c.Kind == LaneCauseKind.Escort), "red counts our boat and its group");
        List<LaneCause> shown = Lanes.FogSafe(redRecord, "blue").ToList();
        Assert.True(shown.All(c => c.Kind == LaneCauseKind.Airfield || c.Kind == LaneCauseKind.Sinking) && shown.Any(c => c.Kind == LaneCauseKind.Sinking),
                    "shown to us: our fields' reach and what we sank, not what red knows of us nor where its groups are");
        Assert.True(Lanes.FogSafe(record, "blue").SequenceEqual(record.Causes), "our own lanes: every cause");
    }

    // A campaign saved and loaded keeps its lanes' qualities, sinkings and covers (not the causes and targets: weighed again at load,
    // the same); the loaded campaign draws the same network and finds every record again.
    public static void LaneStateSavesAndLoads()
    {
        CampaignSim sim = Fixture(fog: false);
        var (segment, record) = Quiet(sim);
        Boat(sim, segment.Mid);
        sim.Lanes.RecordSinking("blue", segment.Mid, sim.State.Now, merchants: 3);
        sim.Lanes.Cover(segment.Id, true);
        Hours(sim, 3);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "Lanes", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null && refused == null, $"loaded ({refused})");
        LaneSegmentState again = loaded.SeaLanes.Segments.Single(s => s.Id == segment.Id);
        Assert.True(again.Quality == record.Quality, "the segment's quality");
        Assert.True(!saved.Contains("\"Causes\"") && !saved.Contains("\"Target\"") && !saved.Contains("Submarine contact"), "causes and targets not saved (weighed again at load)");
        Assert.True(loaded.SeaLanes.Sinkings.Single().Merchants == 3 && loaded.SeaLanes.Covered.Contains(segment.Id) && loaded.SeaLanes.UpdatedThrough == sim.State.SeaLanes.UpdatedThrough,
                    "the sinkings, the cover, the hour");
        var resumed = new CampaignSim(loaded, sim.Nav, sim.Catalog);
        Assert.True(resumed.Lanes.Network.Segments.Select(s => s.Id).SequenceEqual(sim.Lanes.Network.Segments.Select(s => s.Id)), "the same network");
        string Kept(CampaignState s) => string.Join("|", s.SeaLanes.Segments.Select(r => $"{r.Id}:{r.SideId}:{r.Quality}:{r.Target}:{r.Mid}:"
            + string.Join(";", r.Causes.Select(c => $"{c.Kind}{c.Points}{c.Text}")))) + "#" + string.Join(",", s.SeaLanes.Covered.OrderBy(x => x)) + "#" + s.SeaLanes.Sinkings.Count;
        Assert.True(Kept(resumed.State) == Kept(sim.State), "the records found again as they were, their causes and targets weighed again the same");
        Assert.True(CampaignSave.Write(resumed.State, header).Contains("\"Covered\":[\"" + segment.Id.Replace(">", "\\u003e") + "\"]")
                    || CampaignSave.Write(resumed.State, header).Contains("\"Covered\":[\"" + segment.Id + "\"]"), "the cover, a sorted list");
    }

    // A base taken: the lanes drawn again for its new holder (its old side's lane gone, the captor's from its own depot), each new
    // segment over water an old one of its side covered keeping its quality.
    public static void ACaptureRedrawsTheLanes()
    {
        CampaignSim sim = Fixture(fog: false);
        CampaignState state = sim.State;
        BaseDefinition port = Supply.Destinations(state, "blue").First(b => Supply.SourceOf(state, b) is BaseDefinition d && sim.Lanes.Network.Lane(d.id + ">" + b.id) != null && !b.homeland);
        string oldKey = Supply.SourceOf(state, port).id + ">" + port.id;
        foreach (LaneSegmentState r in state.SeaLanes.Segments.Where(r => r.SideId == "blue"))
            r.Quality = 55;
        int version = sim.Lanes.Version;
        sim.Invasions.Capture(port, "red", new List<GroundUnit>());
        Assert.True(sim.Lanes.Version > version && sim.Lanes.Network.Lane(oldKey) == null, $"{oldKey} gone with {port.name}");
        BaseDefinition depot = Supply.SourceOf(state, port);
        Assert.True(depot != null && sim.Lanes.Network.Lane(depot.id + ">" + port.id)?.SideId == "red", $"red's lane to {port.name}");
        Assert.True(state.SeaLanes.Segments.Count == sim.Lanes.Network.Segments.Count, "a record for each segment");
        Assert.True(state.SeaLanes.Segments.Where(r => r.SideId == "blue").All(r => r.Quality == 55 || r.Quality == r.Target),
                    "blue's segments keep their quality (or, new water, start at their target)");
        // ((Audit H03) Inside a step (Lanes.Deferring, as CampaignSim.Advance sets it) a capture is drawn once as the step ends; retaken and
        // lost again within it, the same lanes: nothing drawn.)
        int drawn = sim.Lanes.Version;
        sim.Lanes.Deferring = true;
        sim.Invasions.Capture(port, "blue", new List<GroundUnit>());
        Assert.True(sim.Lanes.Version == drawn, "not drawn inside the step");
        sim.Invasions.Capture(port, "red", new List<GroundUnit>());
        sim.Lanes.Deferring = false;
        Assert.True(!sim.Lanes.Settle() && sim.Lanes.Version == drawn, "retaken and lost again within a step: not drawn again");
        sim.Lanes.Deferring = true;
        sim.Invasions.Capture(port, "blue", new List<GroundUnit>());
        sim.Lanes.Deferring = false;
        Assert.True(sim.Lanes.Settle() && !sim.Lanes.Settle() && sim.Lanes.Network.Lane(oldKey) != null, "retaken: drawn once as the step ends, its lane back");
    }

    // (Audit M03) An airfield draws from its port while its side holds the port; with the port the other side's (a front took one and not
    // the other) it can't, so it is a destination of its own: its lane from its depot (or reported unreached), its own flow row.
    public static void AFieldWhosePortIsLostHasItsOwnLane()
    {
        CampaignSim sim = Fixture(fog: false);
        CampaignState state = sim.State;
        BaseDefinition field = state.Definition.Base("tsuiki");
        Assert.True(field.port == "sasebo" && state.OwnerOf("tsuiki") == "blue" && state.OwnerOf("sasebo") == "blue", "Tsuiki and its port Sasebo, blue's");
        Assert.True(!Supply.Destinations(state, "blue").Contains(field) && sim.Flow.RowOf(field)?.To.id == "sasebo", "draws from Sasebo while blue holds it");
        state.BaseOwner["sasebo"] = "red";
        sim.Lanes.Rebuild();
        sim.Flow.Invalidate();
        Assert.True(Supply.Destinations(state, "blue").Contains(field) && !Supply.Destinations(state, "red").Contains(field), "Sasebo red's: Tsuiki a destination of blue's");
        BaseDefinition depot = Supply.SourceOf(state, field);
        Assert.True(sim.Lanes.Network.Lane(depot?.id + ">" + field.id)?.SideId == "blue" || sim.Lanes.Network.Unreached.Any(u => u.ToId == field.id),
                    $"its own lane from {depot?.name} (or reported)");
        Assert.True(sim.Flow.RowOf(field)?.To.id == field.id, $"its own flow row ({sim.Flow.RowOf(field)?.To.id})");
    }

    // (N1) A record is its water, not its id: after a capture an id can come back over other water (Hamilton taken in
    // Atlantic 1972, red's Kaliningrad–Trondheim lane laid anew, its #1-#4 moved 500 nm; Sasebo taken in Pacific 1985, Yokosuka–Kure's).
    // Every record kept by its id still lies within Lanes.CarryNm of where it was; an id over other water is a new record, its quality and
    // its cover from the water it is on (a cover on the old id doesn't follow the id).
    public static void ARecordStaysWithItsWater()
    {
        foreach (var (folder, baseId, captor) in new[] { ("atlantic_1972_hold_the_gap", "hamilton", "red"), ("east_asia_1985", "sasebo", "red") })
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
            var catalog = SnapshotCatalog.Load(definition.start.Year);
            var sim = new CampaignSim(StateFactory.Create(definition, catalog), Campaign(folder).Nav, catalog);
            sim.Lanes.Update();
            var before = sim.State.SeaLanes.Segments.ToDictionary(r => r.Id, r => (Record: r, Mid: r.Mid));
            var marked = new Dictionary<string, double>();
            // (Each old record marked by its quality, and covered.)
            int i = 0;
            foreach (LaneSegmentState r in sim.State.SeaLanes.Segments)
            {
                r.Quality = marked[r.Id] = 10 + (i++ % 80);
                sim.Lanes.Cover(r.Id, true);
            }
            sim.Invasions.Capture(sim.State.Definition.Base(baseId), captor, new List<GroundUnit>());
            int moved = 0;
            foreach (LaneSegmentState r in sim.State.SeaLanes.Segments)
            {
                LaneSegment segment = sim.Lanes.Network.Segment(r.Id);
                if (!before.TryGetValue(r.Id, out var old))
                    continue;
                double nm = GeoPoint.DistanceNm(old.Mid, segment.Mid);
                if (ReferenceEquals(old.Record, r))
                    Assert.True(nm <= Lanes.CarryNm, $"{folder}: {r.Id} kept by its id {nm:0} nm from where it was");
                else
                {
                    moved++;
                    Assert.True(nm > Lanes.CarryNm, $"{folder}: {r.Id} made new though over the same water ({nm:0} nm)");
                    // (Its quality from the old record nearest its middle, if any lay within CarryNm: not its id's.)
                    var source = before.Values.Where(b => b.Record.SideId == r.SideId && GeoPoint.DistanceNm(b.Mid, segment.Mid) <= Lanes.CarryNm)
                        .OrderBy(b => GeoPoint.DistanceNm(b.Mid, segment.Mid)).ThenBy(b => b.Record.Id, StringComparer.Ordinal).Select(b => (double?)marked[b.Record.Id]).FirstOrDefault();
                    Assert.True(source == null ? r.Quality == r.Target && !sim.Lanes.IsCovered(r.Id) : r.Quality == source && sim.Lanes.IsCovered(r.Id),
                                $"{folder}: {r.Id} over other water: quality {r.Quality}, not its id's {marked[r.Id]} unless the water's");
                }
            }
            Assert.True(moved > 0, $"{folder}: some id came back over other water after {baseId} fell (the case looked at)");
        }
    }
}
