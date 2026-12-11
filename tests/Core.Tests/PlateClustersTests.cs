using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Land unit plates: divisions shown as soon as there is room) The plates'
// tree, cut and layout (Core/Sim/Fronts/PlateClusters): each zoom step refines the one before, no two plates closer than the pitch, the same
// input the same plates, an east-west spread far north measured on the sphere, a front across the dateline, and the hour's hysteresis with
// its once-a-day limit.
internal static class PlateClustersTests
{
    private const double RadPerDeg = Math.PI / 180;

    private static PlateLeaf Leaf(string key, bool ours, string army, string corps, double lat, double lon, string front = "central", string nation = "US") =>
        new PlateLeaf { Key = key, Ours = ours, Front = front, Army = army, Corps = corps, Nation = nation, Lat = lat, Lon = lon, Size = 1 };

    // A Central Front of both sides at 50 degrees north: ours two armies of two and three corps, three stacks a corps a cell (0.22 degrees)
    // apart from north to south, the enemy's the same a degree and a half east.
    private static List<PlateLeaf> CentralFront()
    {
        var leaves = new List<PlateLeaf>();
        int n = 0;
        foreach (bool ours in new[] { true, false })
        {
            double lon0 = ours ? 8.6 : 10.2;
            int corps = 0;
            foreach (var (army, count) in new[] { ("a1", 2), ("a2", 3) })
                for (int c = 0; c < count; c++, corps++)
                    for (int s = 0; s < 3; s++)
                        leaves.Add(Leaf($"d{n++:000}", ours, army, $"{army}c{c}", 52.4 - corps * 0.9 - s * 0.22, lon0 + (corps % 2) * 0.3));
        }
        return leaves;
    }

    private static double Px(double ppd) => ppd / RadPerDeg;

    private static List<PlacedPlate> CutAt(List<PlateNode> roots, double ppd, double lat = 50, double lon = 10, IReadOnlyList<(double, double, double, double)> blocks = null) =>
        new PlateClusters().Cut(roots, lat, lon, Px(ppd), blocks ?? new List<(double, double, double, double)>(), new DateTime(1985, 5, 4, 8, 0, 0), sameStep: false);

    private static readonly double[] Steps = { 11.4, 16, 22.6, 32, 45, 64, 90.5, 128, 181, 256, 362, 512, 724 };

    public static void EachZoomStepRefinesTheOneBefore()
    {
        List<PlateNode> roots = PlateClusters.Build(CentralFront());
        List<PlacedPlate> before = null;
        foreach (double ppd in Steps)
        {
            List<PlacedPlate> now = CutAt(roots, ppd);
            Assert.True(now.Sum(p => p.Node.Leaves.Count) == 30, $"every division in one plate at {ppd} ({now.Sum(p => p.Node.Leaves.Count)})");
            if (before != null)
                foreach (PlacedPlate p in now)
                    Assert.True(before.Any(b => ReferenceEquals(b.Node, p.Node) || p.Node.Under(b.Node)),
                                $"{p.Node.Key} at {ppd} px a degree is a part of a plate drawn a step out");
            before = now;
        }
        Assert.True(CutAt(roots, 11.4).All(p => p.Node.Level == PlateNode.Front), "the whole globe: a plate per side's front");
        Assert.True(CutAt(roots, 724).All(p => p.Node.Level == PlateNode.Stack), "zoomed close: every stack its own plate");
    }

    // On the screen's plane (the orthographic projection about the view's centre), no two laid-out plates of one side's front overlap at any
    // step but a root with no room; across sides, or on a block (a base icon), only a plate marked Overlaps (the other
    // side and the blocks never merge a plate up).
    public static void NoTwoPlatesCloserThanThePitch()
    {
        List<PlateNode> roots = PlateClusters.Build(CentralFront());
        var blocks = new List<(double, double, double, double)> { (51.5, 8.6, 21, 21) };
        var c = new GlobeFraming.Centre(50, 10);
        foreach (double ppd in Steps)
        {
            double s = Px(ppd);
            var boxes = new List<(PlacedPlate Plate, double X0, double Y0, double X1, double Y1)>();
            foreach (PlacedPlate p in CutAt(roots, ppd, blocks: blocks))
            {
                Assert.True(p.Laid, $"{p.Node.Key} laid out at {ppd}");
                GlobeFraming.Project(c, p.Lat, p.Lon, out double x, out double y);
                (x, y) = (x * s, -y * s);
                boxes.Add((p, x - p.Node.WidthPx / 2, y - PlateClusters.PitchY / 2, x + p.Node.WidthPx / 2, y - PlateClusters.PitchY / 2 + p.Node.HeightPx));
            }
            for (int i = 0; i < boxes.Count; i++)
            {
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    var (a, b) = (boxes[i], boxes[j]);
                    bool overlap = a.X0 < b.X1 - 0.01 && b.X0 < a.X1 - 0.01 && a.Y0 < b.Y1 - 0.01 && b.Y0 < a.Y1 - 0.01;
                    bool sameFront = ReferenceEquals(a.Plate.Node.Root, b.Plate.Node.Root);
                    Assert.True(!overlap || (sameFront ? a.Plate.Node.Parent == null || b.Plate.Node.Parent == null : a.Plate.Overlaps || b.Plate.Overlaps),
                                $"{a.Plate.Node.Key} and {b.Plate.Node.Key} apart at {ppd} px a degree");
                }
                GlobeFraming.Project(c, 51.5, 8.6, out double bx, out double by);
                (bx, by) = (bx * s, -by * s);
                bool onBlock = boxes[i].X0 < bx + 10.5 && bx - 10.5 < boxes[i].X1 && boxes[i].Y0 < by + 10.5 && by - 10.5 < boxes[i].Y1;
                Assert.True(!onBlock || boxes[i].Plate.Overlaps, $"{boxes[i].Plate.Node.Key} steps aside from the base icon at {ppd}");
            }
        }
    }

    // A front in contact: both sides' stacks along one north-south line a cell (0.22 degrees) apart east-west, nearer
    // than any offset clears. From 64 to 256 px a degree neither side collapses to a whole-front plate: they overlap the other side instead.
    public static void AFrontInContactKeepsItsPlates()
    {
        var leaves = new List<PlateLeaf>();
        int n = 0;
        foreach (bool ours in new[] { true, false })
            for (int army = 0; army < 2; army++)
                for (int corps = 0; corps < 2; corps++)
                    for (int s = 0; s < 3; s++)
                    {
                        int row = (army * 2 + corps) * 3 + s;
                        leaves.Add(Leaf($"d{n++:000}", ours, $"a{army}", $"a{army}c{corps}", 52.0 - row * 0.22, ours ? 10.0 : 10.22));
                    }
        List<PlateNode> roots = PlateClusters.Build(leaves);
        foreach (double ppd in new[] { 64, 90.5, 128, 181, 256 })
        {
            List<PlacedPlate> placed = CutAt(roots, ppd, 50.8, 10.1);
            Assert.True(placed.All(p => p.Node.Level != PlateNode.Front), $"no whole-front plate at {ppd} px a degree ({string.Join(", ", placed.Select(p => p.Node.Key))})");
            Assert.True(placed.Sum(p => p.Node.Leaves.Count) == leaves.Count, $"every division in one plate at {ppd}");
        }
        // ((The re-score) At 64: four corps plates a side, ours (placed after the enemy's) stepping to the offset of least overlap, under 30 %
        // of a box shared; at 256: every stack its own plate, none overlapping.)
        List<PlacedPlate> far = CutAt(roots, 64, 50.8, 10.1);
        Assert.True(far.Count(p => p.Node.Level == PlateNode.Corps) == 8, $"eight corps plates at 64 ({far.Count(p => p.Node.Level == PlateNode.Corps)})");
        var c = new GlobeFraming.Centre(50.8, 10.1);
        (double X0, double Y0, double X1, double Y1) Box(PlacedPlate p)
        {
            GlobeFraming.Project(c, p.Lat, p.Lon, out double x, out double y);
            (x, y) = (x * Px(64), -y * Px(64));
            return (x - p.Node.WidthPx / 2, y - PlateClusters.PitchY / 2, x + p.Node.WidthPx / 2, y - PlateClusters.PitchY / 2 + p.Node.HeightPx);
        }
        foreach (PlacedPlate p in far.Where(p => p.Overlaps))
        {
            Assert.True(p.Node.Ours, $"{p.Node.Key}: the one stepping aside is ours");
            var a = Box(p);
            double shared = far.Where(o => !ReferenceEquals(o, p)).Select(Box)
                .Sum(b => Math.Max(0, Math.Min(a.X1, b.X1) - Math.Max(a.X0, b.X0)) * Math.Max(0, Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0)));
            Assert.True(shared < 0.3 * (a.X1 - a.X0) * (a.Y1 - a.Y0), $"{p.Node.Key}: {100 * shared / ((a.X1 - a.X0) * (a.Y1 - a.Y0)):0} % of its box shared at 64");
        }
        List<PlacedPlate> close = CutAt(roots, 256, 50.8, 10.1);
        Assert.True(close.Count(p => p.Node.Level == PlateNode.Stack) == 24 && close.All(p => !p.Overlaps), "close in, 24 stacks, none overlapping");
    }

    // (The fog as before) Three unidentified enemy corps in one continuous north-south line
    // (Red Storm Rising's NATO as the Pact sees it through the fog, three divisions a corps a cell apart) are three corps plates at 128 px a
    // degree, as the old map's three XX+ counters, never one pooled blind plate; none carries a real corps, a name or an exact count.
    public static void UnidentifiedEnemyCorpsKeepAPlateEach()
    {
        DynamicCampaignMod.Core.State.CampaignState state = LandFrontTests.NewState("atlantic_1972_red_storm_rising");
        bool fog = state.Definition.fogOfWar;
        state.Definition.fogOfWar = true;
        try
        {
            LandFronts land = LandFrontTests.LandOf(state);
            var corps = new FrontCorps(state, land);
            string player = state.PlayerSideId;
            corps.Resolve();
            var chosen = state.Fronts.Divisions.Where(d => d.SideId != player && corps.CorpsIdOf(d) != null && !corps.IsAttached(d) && land.Map.Cell(d.CellId) != null)
                .GroupBy(d => land.FrontOf(land.Map.Cell(d.CellId)))
                .Select(f => f.GroupBy(d => corps.CorpsIdOf(d)).Where(k => k.Count() >= 3).OrderBy(k => k.Key, StringComparer.Ordinal).Take(3).ToList())
                .First(f => f.Count == 3);
            var units = new List<CounterUnit>();
            int row = 0;
            foreach (var k in chosen)
                foreach (DivisionState d in k.OrderBy(d => d.Id, StringComparer.Ordinal).Take(3))
                    units.Add(new CounterUnit { Division = d, Ours = false, Known = CounterKnowledge.Contact, CellId = d.CellId, At = new GeoPoint(52.0 - 0.22 * row++, 10.2) });
            List<PlateNode> roots = corps.PlateTree(units, corps.Groups(units, player), player, (node, name) => name == null ? (PlateClusters.PitchX, PlateClusters.PitchY) : (Math.Max(52, 6.0 * name.Length + 8), 40.0), out _);
            List<PlacedPlate> placed = CutAt(roots, 128, 51.1, 10.2);
            Assert.True(placed.Count(p => p.Node.Level == PlateNode.Corps) == 3, $"three corps plates at 128 ({string.Join(", ", placed.Select(p => p.Node.Key))})");
            string front = land.FrontOf(land.Map.Cell(chosen[0].First().CellId));
            foreach (PlacedPlate p in placed)
            {
                var c = (CorpsCounter)p.Node.Tag;
                // (Every blind part keyed "e:?@front#<hash>", its CorpsId "?", no real corps id in its key.)
                Assert.True(c.Blind && c.Corps.Count == 0 && FrontCorps.PlateName(p.Node) == null && !c.Count.All(char.IsDigit) && chosen.All(k => !p.Node.Key.Contains(k.Key))
                            && c.CorpsId == "?" && c.Key.StartsWith("e:?@" + front + "#", StringComparison.Ordinal) && c.Key.Length == ("e:?@" + front + "#").Length + 8,
                            $"{p.Node.Key}: blind, no corps, no name, a band ({c.Count}), keyed by a hash ({c.Key})");
            }
            // ((Part 2: a test that can fail) Stable from hour to hour: with the first corps gone (its divisions no longer seen),
            // the other two keep their keys; an order-numbered key would renumber them.)
            corps.PlateTree(units, corps.Groups(units, player), player, (node, name) => (PlateClusters.PitchX, PlateClusters.PitchY), out Dictionary<CounterUnit, CorpsCounter> before);
            var left = units.Where(u => corps.CorpsIdOf(u.Division) != chosen[0].Key).Reverse().ToList();
            corps.PlateTree(left, corps.Groups(left, player), player, (node, name) => (PlateClusters.PitchX, PlateClusters.PitchY), out Dictionary<CounterUnit, CorpsCounter> after);
            Assert.True(left.Count == 6 && left.All(u => before[u].Key == after[u].Key) && before.Values.Select(c => c.Key).Distinct().Count() == 3,
                        "the blind keys stable when another blind corps goes");
        }
        finally
        {
            state.Definition.fogOfWar = fog;
        }
    }

    // A side's front holding an identified enemy army and his blind army is blind itself (FrontCorps.Combine): XX+, a
    // band, never named after the identified formation alone.
    public static void AnEnemyFrontWithBlindPartsIsBlind()
    {
        DynamicCampaignMod.Core.State.CampaignState state = LandFrontTests.NewState("atlantic_1972_red_storm_rising");
        bool fog = state.Definition.fogOfWar;
        state.Definition.fogOfWar = true;
        try
        {
            LandFronts land = LandFrontTests.LandOf(state);
            var corps = new FrontCorps(state, land);
            string player = state.PlayerSideId;
            corps.Resolve();
            var front = state.Fronts.Divisions.Where(d => d.SideId != player && corps.CorpsIdOf(d) != null && !corps.IsAttached(d) && land.Map.Cell(d.CellId) != null)
                .GroupBy(d => land.FrontOf(land.Map.Cell(d.CellId))).Select(f => f.GroupBy(d => corps.CorpsIdOf(d)).OrderBy(k => k.Key, StringComparer.Ordinal).ToList())
                .First(f => f.Count >= 2);
            var units = new List<CounterUnit>();
            int row = 0;
            for (int i = 0; i < 2; i++)
                foreach (DivisionState d in front[i].OrderBy(d => d.Id, StringComparer.Ordinal).Take(2))
                    units.Add(new CounterUnit { Division = d, Ours = false, Known = i == 0 ? CounterKnowledge.Exact : CounterKnowledge.Contact, CellId = d.CellId, At = new GeoPoint(52.0 - 0.6 * row++, 10.2) });
            List<PlateNode> roots = corps.PlateTree(units, corps.Groups(units, player), player, (node, name) => (PlateClusters.PitchX, PlateClusters.PitchY), out _);
            Assert.True(roots.Count == 1 && roots[0].Children.Count == 2, $"one enemy front of two armies ({string.Join(", ", roots.SelectMany(r => r.Children).Select(c => c.Key))})");
            var combined = (CorpsCounter)roots[0].Tag;
            Assert.True(combined.Blind && combined.Mark == "XX+" && combined.Name == FrontCorps.BlindName, $"the front's merge blind ({combined.Mark} {combined.Name})");
        }
        finally
        {
            state.Definition.fogOfWar = fog;
        }
    }

    // (Land unit plates, part 2) The states' rule for a plate (FrontCorps.Shown): moving, withdrawing and in reserve from half its divisions,
    // attacking, under attack and low supply from any (the attack's side by most).
    public static void APlatesStatesFollowTheRule()
    {
        var s = new FrontCorps.PlateState { Divisions = 4, Moving = 2, Withdrawing = 1, Reserve = 1, Attacking = 1, AttackWest = 1, UnderAttack = 1, LowSupply = 1 };
        var shown = FrontCorps.Shown(s);
        Assert.True(shown.Moving && shown.Attack == -1 && !shown.Withdrawing && !shown.Reserve && shown.UnderAttack && shown.LowSupply, "half moving, one attacking west");
        s = new FrontCorps.PlateState { Divisions = 2, Withdrawing = 1, Reserve = 1 };
        shown = FrontCorps.Shown(s);
        Assert.True(!shown.Moving && shown.Attack == 0 && shown.Withdrawing && shown.Reserve && !shown.UnderAttack && !shown.LowSupply, "half withdrawing, half in reserve");
        var none = FrontCorps.Shown(new FrontCorps.PlateState());
        Assert.True(!none.Moving && none.Attack == 0 && !none.UnderAttack, "no divisions: nothing");
    }

    // ((Part 2) FrontCorps.PlateStates on a real land war (Korea, East Asia 1985), each state from the field it reads: a division
    // cut off (FrontCorpsState.CutOffSince) counts as cut off, one in a cell with low supply as low supply, one in a cell an enemy division
    // attacks as under attack, one with MovingTo as moving.)
    public static void PlateStatesReadTheLandWar()
    {
        DynamicCampaignMod.Core.State.CampaignState state = LandFrontTests.NewState("east_asia_1985");
        LandFronts land = LandFrontTests.LandOf(state);
        var corps = new FrontCorps(state, land);
        string player = state.PlayerSideId;
        var ours = state.Fronts.Divisions.Where(d => d.SideId == player && land.Map.Cell(d.CellId) != null).OrderBy(d => d.Id, StringComparer.Ordinal).ToList();
        CounterUnit Unit(DivisionState d) => new CounterUnit { Division = d, Ours = true, Known = CounterKnowledge.Exact, CellId = d.CellId, At = land.Map.Cell(d.CellId).Centre };
        DivisionState a = ours[0], b = ours[1], c = ours[2];
        state.Fronts.Corps.CutOffSince[a.Id] = state.Now.AddHours(-3);
        Assert.True(corps.PlateStates(new List<CounterUnit> { Unit(a) }).CutOff == 1 && corps.PlateStates(new List<CounterUnit> { Unit(b) }).CutOff == 0, "cut off read");
        b.MovingTo = land.Map.Cell(b.CellId).Id;
        Assert.True(corps.PlateStates(new List<CounterUnit> { Unit(b) }).Moving == 1, "moving read");
        b.MovingTo = null;
        DivisionState enemy = state.Fronts.Divisions.First(d => d.SideId != player);
        enemy.Attacking = c.CellId;
        state.Fronts.SteppedThrough = state.Fronts.SteppedThrough.AddHours(1);
        Assert.True(corps.PlateStates(new List<CounterUnit> { Unit(c) }).UnderAttack == 1 && corps.PlateStates(new List<CounterUnit> { Unit(b) }).UnderAttack == (b.CellId == c.CellId ? 1 : 0),
                    "under attack read");
        enemy.Attacking = null;
        // (Low supply: one of ours standing for a moment in a cell the enemy holds, where our supply is nil, against one in a well supplied cell.)
        DivisionState full = ours.First(d => 100 * land.SupplyAt(land.Map.Cell(d.CellId), d.SideId) >= FrontCorps.LowSupplyBelow);
        string home = b.CellId;
        b.CellId = enemy.CellId;
        double supply = 100 * land.SupplyAt(land.Map.Cell(b.CellId), b.SideId);
        int lowCount = corps.PlateStates(new List<CounterUnit> { Unit(b) }).LowSupply;
        b.CellId = home;
        Assert.True(supply < FrontCorps.LowSupplyBelow && lowCount == 1 && corps.PlateStates(new List<CounterUnit> { Unit(full) }).LowSupply == 0,
                    $"low supply read ({supply:0} % in the enemy's cell)");
    }

    public static void TheSameInputGivesTheSamePlates()
    {
        List<PlateLeaf> leaves = CentralFront();
        var shuffled = leaves.OrderBy(l => (l.Key.GetHashCode() * 7919) % 101).ThenByDescending(l => l.Key).ToList();
        foreach (double ppd in new[] { 22.6, 90.5, 256 })
        {
            string a = string.Join(";", CutAt(PlateClusters.Build(leaves), ppd).Select(p => $"{p.Node.Key}@{p.Lat:0.000000},{p.Lon:0.000000}"));
            string b = string.Join(";", CutAt(PlateClusters.Build(shuffled), ppd).Select(p => $"{p.Node.Key}@{p.Lat:0.000000},{p.Lon:0.000000}"));
            Assert.True(a == b, $"the same plates at {ppd} whatever the order of the divisions");
        }
    }

    // Two stacks of one corps half a degree of longitude apart at 65 degrees north stand cos(65) of that apart on the globe: still one plate
    // where the flat map's sum (half a degree times the pixels a degree, over the 44 px pitch from 88 px a degree) would have split them, two
    // only once the sphere's distance is a pitch wide (about 208 px a degree).
    public static void AnEastWestSpreadFarNorthIsMeasuredOnTheSphere()
    {
        List<PlateNode> roots = PlateClusters.Build(new[] { Leaf("d1", true, "a", "c", 65, 20), Leaf("d2", true, "a", "c", 65, 20.5) });
        Assert.InRange(roots[0].Children[0].Children[0].Need / Px(1), 200, 216, "the corps splits at about 208 px a degree");
        Assert.True(CutAt(roots, 150, 65, 20.25).Count == 1, "one plate at 150 px a degree");
        Assert.True(CutAt(roots, 260, 65, 20.25).Count == 2, "two at 260");
    }

    // A corps across the dateline (179.9 E, 179.9 W, 179.7 W, as the campaign may write them): anchored on its own land by the 180th meridian
    // (never at 0), one plate far out, three close in, laid out by the date line.
    public static void AFrontAcrossTheDateline()
    {
        var leaves = new[] { Leaf("d1", true, "a", "c", 0, 179.9, "pacific"), Leaf("d2", true, "a", "c", 0, -179.9, "pacific"), Leaf("d3", true, "a", "c", 0, -179.7, "pacific") };
        List<PlateNode> roots = PlateClusters.Build(leaves);
        PlateNode corps = roots[0].Children[0].Children[0];
        Assert.True(Math.Abs(GeoPoint.Lon180(corps.Lon - 180)) < 0.25, $"anchored by the dateline ({corps.Lon})");
        Assert.True(corps.Need / Px(1) < 400, $"its stacks close together ({corps.Need / Px(1):0} px a degree to split)");
        Assert.True(CutAt(roots, 64, 0, 180).Count == 1, "one plate at 64 px a degree");
        List<PlacedPlate> close = CutAt(roots, 512, 0, -179.5);
        Assert.True(close.Count == 3 && close.All(p => p.Laid && Math.Abs(GeoPoint.Lon180(p.Lon - 180)) < 0.5), "three plates by the dateline at 512");
    }

    // The largest campaign (Red Storm Rising, its first night, the Pact's view through the fog), through the map's own pipeline (FrontCounters
    // .Visible, FrontCorps.Groups, PlateTree): every division the fog shows in exactly one plate at every band, plates never more than the
    // divisions; the plates in a 1920 x 1080 view over Fulda counted and written out.
    // ((Divisions and brigades show earlier, smaller if needed, so they do not
    // overlap) Both campaigns of 1972 (Red Storm Rising, Hold the Gap), each at both plate sizes (PlateSizes: COMPACT and SMALL, the boxes the
    // map uses): every division in one plate, no two plates of one front overlapping on the screen, the band table printed.)
    public static void TheLargestCampaignByBand()
    {
        foreach (string folder in new[] { "atlantic_1972_red_storm_rising", "atlantic_1972_hold_the_gap" })
        {
            DynamicCampaignMod.Core.State.CampaignState state = LandFrontTests.NewState(folder);
            LandFronts land = LandFrontTests.LandOf(state);
            var corps = new FrontCorps(state, land);
            string player = state.PlayerSideId;
            List<CounterUnit> units = FrontCounters.Visible(state, land, player, new List<(GeoPoint, double)>());
            foreach (bool small in new[] { false, true })
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                List<PlateNode> roots = corps.PlateTree(units, corps.Groups(units, player), player, (node, name) =>
                {
                    PlateSizes.Apply(node, node.Ours, small, node.Leaves.Count >= 2, false, name);
                    return (node.WidthPx, node.HeightPx);
                }, out _);
                double treeMs = clock.Elapsed.TotalMilliseconds;
                Assert.True(roots.Sum(r => r.Leaves.Count) == units.Count && units.Count > 50, $"{folder}: every visible division in the tree ({units.Count})");
                var lines = new List<string>();
                foreach (var (band, ppd, lat, lon) in new[] { ("A globe", 11.4, 50.0, 10.0), ("B opening", 22.6, 50.5, 9.7), ("B", 32.0, 50.5, 9.7), ("B theatre", 45.0, 50.5, 9.7),
                                                              ("C front", 64.0, 50.5, 9.7), ("C front", 128.0, 50.5, 9.7), ("D close", 256.0, 50.5, 9.7) })
                {
                    clock.Restart();
                    var plates = new PlateClusters();
                    List<PlacedPlate> placed = plates.Cut(roots, lat, lon, Px(ppd), new List<(double, double, double, double)>(), new DateTime(1972, 6, 1, 8, 0, 0), sameStep: false);
                    double ms = clock.Elapsed.TotalMilliseconds;
                    Assert.True(placed.Sum(p => p.Node.Leaves.Count) == units.Count && placed.Count <= units.Count, $"{folder} {band} at {ppd}: each division in one plate");
                    var c = new GlobeFraming.Centre(lat, lon);
                    var boxes = new List<(PlacedPlate P, double X0, double Y0, double X1, double Y1)>();
                    foreach (PlacedPlate p in placed.Where(p => p.Laid))
                    {
                        GlobeFraming.Project(c, p.Lat, p.Lon, out double x, out double y);
                        (x, y) = (x * Px(ppd), -y * Px(ppd));
                        boxes.Add((p, x - p.Node.WidthPx / 2, y - p.Node.TopPx, x + p.Node.WidthPx / 2, y - p.Node.TopPx + p.Node.HeightPx));
                    }
                    for (int i = 0; i < boxes.Count; i++)
                        for (int j = i + 1; j < boxes.Count; j++)
                        {
                            var (a, b) = (boxes[i], boxes[j]);
                            if (!ReferenceEquals(a.P.Node.Root, b.P.Node.Root) || a.P.Node.Parent == null || b.P.Node.Parent == null)
                                continue;
                            bool overlap = a.X0 < b.X1 - 0.01 && b.X0 < a.X1 - 0.01 && a.Y0 < b.Y1 - 0.01 && b.Y0 < a.Y1 - 0.01;
                            Assert.True(!overlap, $"{folder} {(small ? "SMALL" : "COMPACT")} at {ppd}: {a.P.Node.Key} and {b.P.Node.Key} of one front apart");
                        }
                    int inView = boxes.Count(b => Math.Abs((b.X0 + b.X1) / 2) <= 960 && Math.Abs((b.Y0 + b.Y1) / 2) <= 540);
                    lines.Add($"{band} {ppd} px/deg: {placed.Count} plates ({inView} in a 1920x1080 view; fronts {placed.Count(p => p.Node.Level == PlateNode.Front)}, armies "
                              + $"{placed.Count(p => p.Node.Level == PlateNode.Army)}, corps {placed.Count(p => p.Node.Level == PlateNode.Corps)}, stacks {placed.Count(p => p.Node.Level == PlateNode.Stack)}, "
                              + $"overlapping {placed.Count(p => p.Overlaps)}, merged up by the layout {plates.Collapses}, names shown {placed.Count(p => p.NameShown)} of "
                              + $"{placed.Count(p => p.Node.NameWidthPx > 0)}; the enemy's {placed.Count(p => !p.Node.Ours)}) in {ms:0.0} ms");
                }
                Console.WriteLine($"    {folder} {(small ? "SMALL" : "COMPACT")}, {units.Count} divisions seen by the player ({player}), tree in {treeMs:0.0} ms:\n    " + string.Join("\n    ", lines));
                // ((The re-score) No whole-front plate over the Central Front in the front zoom (Red Storm Rising's: Hold the Gap keeps one small
                // front whose two armies stand within a plate of each other).)
                if (folder.EndsWith("red_storm_rising", StringComparison.Ordinal))
                    Assert.True(CutAt(roots, 128, 50.5, 9.7).All(p => p.Node.Level != PlateNode.Front), $"{folder}: no front plate at 128 px a degree");
            }
        }
    }

    // At a standing zoom, the hour's moves split a corps only past 1.25 times its need, and a side's front changes at most once a campaign
    // day: a corps that split this morning stays split when its stacks close up again the same day, merged the next.
    public static void AtAStandingZoomAMergeChangesAtMostOnceADay()
    {
        const double s = 10000;
        double Gap(double share) => PlateClusters.PitchY * share / s / RadPerDeg;
        List<PlateNode> At(double share) => PlateClusters.Build(new[] { Leaf("d1", true, "a", "c", 50, 10), Leaf("d2", true, "a", "c", 50 - Gap(share), 10) });
        var plates = new PlateClusters();
        var none = new List<(double, double, double, double)>();
        var day = new DateTime(1985, 5, 4);
        int Count(double share, DateTime when, bool same) => plates.Cut(At(share), 50, 10, s, none, when, same).Count;
        Assert.True(Count(0.9, day.AddHours(8), false) == 1, "too close at the zoom step: one plate");
        Assert.True(Count(1.1, day.AddHours(9), true) == 1, "past the need, short of 1.25 times it: still one");
        Assert.True(Count(1.5, day.AddHours(10), true) == 2 && plates.Changes == 1, "past 1.25 times it: split");
        Assert.True(Count(0.9, day.AddHours(11), true) == 2 && plates.Held == 1, "closed up the same day: held split");
        Assert.True(Count(0.9, day.AddHours(25), true) == 1, "the next day: merged");
        Assert.True(Count(1.1, day.AddHours(26), false) == 2, "a new zoom step: the plain cut at once");
    }
}
