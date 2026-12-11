using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;

namespace DynamicCampaignMod.Core.Sim
{
    // (Land unit plates) One division as the plates see it: whose, on which front, in which
    // army and corps part (the map's FrontCorps.Armies and Groups keys), its nation, where it is drawn (its cell's or sector's centre), its size
    // (LandBattle.Size: a brigade a third), and the caller's own object (the map's CounterUnit).
    internal sealed class PlateLeaf
    {
        public string Key, Front, Army, Corps, Nation;
        public bool Ours;
        public double Lat, Lon, Size;
        public object Tag;
    }

    // (Land unit plates) A node of the plates' tree: a stack (one side's divisions of one corps part and nation in one place), a corps part,
    // an army, or a side's whole front. Its anchor is the member stack nearest its divisions' median (a medoid: always one of its own places on
    // land, never the sea between them); Need is the pixels a radian at which its children no longer touch at the pitch (0: one child, or all at
    // one place: always split).
    internal sealed class PlateNode
    {
        public const int Stack = 0, Corps = 1, Army = 2, Front = 3;
        public int Level;
        public string Key, FrontId;
        public bool Ours;
        public PlateNode Parent;
        public readonly List<PlateNode> Children = new List<PlateNode>();
        // Every division under it (a stack's own).
        public readonly List<PlateLeaf> Leaves = new List<PlateLeaf>();
        public double Lat, Lon, Size;
        public double Need, Spread;
        // Its box on the screen (px): the pitch, or the caller's (PlateSizes); TopPx: from its point up to its box's top (the box hangs
        // HeightPx - TopPx under the point). (A name is no longer part of the box: NameWidthPx and
        // NameHeightPx, under the box, drawn only where clear (PlacedPlate.NameShown).)
        public double WidthPx = PlateClusters.PitchX, HeightPx = PlateClusters.PitchY, TopPx = PlateClusters.PitchY / 2;
        public double NameWidthPx, NameHeightPx;
        public object Tag;

        public PlateNode Root
        {
            get
            {
                PlateNode n = this;
                while (n.Parent != null)
                    n = n.Parent;
                return n;
            }
        }

        public bool Under(PlateNode ancestor)
        {
            for (PlateNode n = Parent; n != null; n = n.Parent)
                if (ReferenceEquals(n, ancestor))
                    return true;
            return false;
        }

        public override string ToString() => $"{Key} (level {Level}, {Leaves.Count} div)";
    }

    // (Land unit plates) A plate as laid out: its node, where it is drawn (latitude, longitude in its plane centre's turn), whether it overlaps
    // (another side's or front's plate, a block, or a side's whole front with no room) and whether it was laid out at all (false: behind the
    // horizon, left at its anchor).
    internal sealed class PlacedPlate
    {
        public PlateNode Node;
        public double Lat, Lon;
        public bool Overlaps, Laid;
        // ((Names are never cut by neighbouring plates nor written over base names.) A named plate's name drawn only
        // when its line under the plate is clear of every other plate and block; else the plate goes without it (the tooltip has it).
        public bool NameShown;
    }

    // ((Not too wide, a more crowded feel: divisions and brigades show earlier, smaller where needed so they do not overlap; the
    // enemy drawn with NATO symbols, never a plain square.) The plates' sizes, one source for the
    // drawing (UI/Kit/LandPlate) and the layout: ours a 3:2 APP-6 frame (COMPACT 24 x 16, SMALL 18 x 12), its count box beside it only for
    // two formations or more or a cut-off plate (COMPACT 10, SMALL 9 wide; cut off 16 / 14 for "14h"), the mark over it, two bars under it;
    // the enemy's the NATO hostile diamond about as tall as ours with its bars (COMPACT 22, SMALL 17), his size band in a box left of it
    // (16 x 14 / 14 x 11). The layout box is the plate and Margin all round; a name (army, front plates) under it apart.
    internal static class PlateSizes
    {
        public const double Margin = 2, NameGap = 2, NameHeight = 12;

        public static double Frame(bool small) => small ? 18 : 24;
        public static double FrameHeight(bool small) => small ? 12 : 16;
        public static double CountWidth(bool small, bool cut) => cut ? (small ? 14 : 16) : small ? 9 : 10;
        public static double MarkHeight(bool small) => small ? 8 : 9;
        public static double Bar(bool small) => small ? 1.5 : 2;
        public static double Diamond(bool small) => small ? 17 : 22;
        public static double BandWidth(bool small) => small ? 14 : 16;
        public static double BandHeight(bool small) => small ? 11 : 14;
        public static double LetterPx(bool small) => small ? 5.4 : 6.0;

        // The frame's (ours) or the diamond's (the enemy's) top: under the mark and a pixel.
        public static double BodyTop(bool small) => MarkHeight(small) + 1;

        // A plate's own width and height on the screen (its name apart): ours the count box (when shown) and the frame, mark, frame, two bars;
        // the enemy's the band box, a pixel, the diamond, under the mark.
        public static (double W, double H) Plate(bool ours, bool small, bool count, bool cut)
        {
            double top = BodyTop(small);
            if (!ours)
                return (BandWidth(small) + 1 + Diamond(small), top + Diamond(small));
            double bar = Bar(small);
            return ((count || cut ? CountWidth(small, cut) : 0) + Frame(small), top + FrameHeight(small) + 1 + bar + 1 + bar);
        }

        // A node's layout box from its plate: the plate and Margin all round, its point at the plate's middle; a name's line under it.
        public static void Apply(PlateNode node, bool ours, bool small, bool count, bool cut, string name)
        {
            var (w, h) = Plate(ours, small, count, cut);
            (node.WidthPx, node.HeightPx, node.TopPx) = (w + 2 * Margin, h + 2 * Margin, h / 2 + Margin);
            (node.NameWidthPx, node.NameHeightPx) = string.IsNullOrEmpty(name) ? (0, 0) : (LetterPx(small) * name.Length + 8, NameHeight);
        }
    }

    // (Land unit plates: divisions as soon
    // as there is room: single divisions as soon as there is room, merged into a corps plate, then an army plate, only where two would overlap;
    // the whole globe shows armies or one plate per front; at a standing zoom a merge changes at most once a day.) Pure, tested
    // (PlateClustersTests):
    // - THE TREE (Build, once a land-war hour or a unit change): divisions into stacks (one place, one corps part, one nation), stacks into their
    //   corps part, corps parts into their army, armies into one node per side per front. Each node's anchor a medoid, its Need from its
    //   children's places on its own tangent plane (sphere-correct: an east-west spread at 65 degrees north counts its cos(latitude)).
    // - THE CUT (Cut, at a settled zoom step or after a pan has settled): a node split where its children fit at the pitch at the zoom's pixels
    //   a radian times its front's squeeze towards the limb (its anchor's z on the orthographic globe, at least MinSqueeze), else drawn. A pure
    //   function of the tree, the zoom and the view's centre: zooming out only merges, zooming in only splits.
    // - THE LAYOUT, on the screen's own plane (the orthographic projection about the view's centre: the squeeze and the dateline taken care of
    //   by the projection itself; a front far towards the limb or behind it on its own tangent plane at MinSqueeze): each drawn plate at its
    //   anchor, plates sharing one place side by side in a row, each trying the Offsets in order, free of the plates placed before it and of
    //   the blocks (base icons, key-city dots: units step aside from base icons and key-city dots only;
    //   names are drawn over units); none clear of its own side's front, its first ancestor of more than one child drawn instead (merged
    //   up); clear of its own front but not of the other side's plates, another front's or a block, it takes the offset of least overlap and
    //   is marked Overlaps (the two sides of a front in contact stand a cell apart, nearer than any offset clears).
    //   Plates placed larger first (level, then size), then by key: deterministic.
    // - AT A STANDING ZOOM (the hour's cut, `sameStep`): a node's merged or split state changes only past the threshold by SplitMargin (split at
    //   1.25 x, merged under 1 x), and a side's front changes at most once a campaign day (the land war's own limit), else it keeps its states.
    internal sealed class PlateClusters
    {
        // The layout pitch (a plate 40 x 30 with its mark, 4 px apart), the hourly hysteresis, the squeeze's floor (where the front panels' limb
        // fade halves them: UI/Map/FrontLayer).
        public const double PitchX = 44, PitchY = 30, SplitMargin = 1.25, MinSqueeze = 0.35;
        // (The brief: "its anchor, then ±16 px right and left, then 12 px down, then the lower diagonals"; a seventh, 12 px up, last.) Screen
        // pixels, y down.
        // ((City names were written across plates; a plate on a name's line cannot clear it: the
        // seven reach 12 px up or down and a 30 px plate needs about 22 to clear a 13 px name) Two more, last: 24 px down, 24 px up.)
        public static readonly (double X, double Y)[] Offsets = { (0, 0), (16, 0), (-16, 0), (0, 12), (16, 12), (-16, 12), (0, -12), (0, 24), (0, -24) };
        // (A block's share of an overlap, a plate's being 1: with no place clear, a plate covers a name or an icon sooner than another plate.)
        public const double BlockWeight = 0.25;
        // At most so many collapse passes a layout (each merges at least one plate one level up).
        public const int MaxPasses = 48;
        private const double GridPx = 64;

        // The last cut's split states (node key: true split, false drawn) and the campaign day each side's front last changed at a standing zoom.
        private readonly Dictionary<string, bool> _split = new Dictionary<string, bool>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _changed = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        // (The tests' and the log's measures) Sides' fronts changed at a standing zoom, held back by the daily limit, the last layout's collapses.
        public int Changes, Held, Collapses;

        // --- The tree --------------------------------------------------------------------------------------------------------------------

        // The tree from `leaves` (any order: the same tree): a root per side and front, ours first, then by front. `box`: a node's box on the
        // screen (null: the pitch), asked once each node is anchored, before the Needs are worked out.
        public static List<PlateNode> Build(IEnumerable<PlateLeaf> leaves, Func<PlateNode, (double W, double H)> box = null)
        {
            var fronts = new Dictionary<string, PlateNode>(StringComparer.Ordinal);
            var armies = new Dictionary<string, PlateNode>(StringComparer.Ordinal);
            var corps = new Dictionary<string, PlateNode>(StringComparer.Ordinal);
            var stacks = new Dictionary<string, PlateNode>(StringComparer.Ordinal);
            foreach (PlateLeaf leaf in leaves.OrderBy(l => l.Key, StringComparer.Ordinal))
            {
                string frontKey = (leaf.Ours ? "fo:" : "fe:") + (leaf.Front ?? "");
                PlateNode front = Node(fronts, frontKey, PlateNode.Front, null, leaf);
                // (Keyed under their parent: a key met under two parents (bad input) makes two nodes, never a node with two parents.)
                PlateNode army = Node(armies, frontKey + "|" + (leaf.Army ?? "-"), PlateNode.Army, front, leaf);
                PlateNode part = Node(corps, army.Key + "|" + (leaf.Corps ?? "-"), PlateNode.Corps, army, leaf);
                string place = leaf.Lat.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "," + leaf.Lon.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                PlateNode stack = Node(stacks, part.Key + "|" + place + "|" + (leaf.Nation ?? ""), PlateNode.Stack, part, leaf);
                foreach (PlateNode n in new[] { stack, part, army, front })
                {
                    n.Leaves.Add(leaf);
                    n.Size += leaf.Size;
                }
            }
            var roots = fronts.Values.OrderByDescending(f => f.Ours).ThenBy(f => f.Key, StringComparer.Ordinal).ToList();
            foreach (PlateNode root in roots)
                Prepare(root, box);
            return roots;
        }

        private static PlateNode Node(Dictionary<string, PlateNode> nodes, string key, int level, PlateNode parent, PlateLeaf leaf)
        {
            if (!nodes.TryGetValue(key, out PlateNode n))
            {
                nodes[key] = n = new PlateNode { Key = key, Level = level, FrontId = leaf.Front, Ours = leaf.Ours, Parent = parent };
                parent?.Children.Add(n);
            }
            return n;
        }

        // A node's children in key order, its anchor (children first), its box, then its Need and spread.
        private static void Prepare(PlateNode n, Func<PlateNode, (double W, double H)> box)
        {
            n.Children.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            foreach (PlateNode child in n.Children)
                Prepare(child, box);
            Anchor(n);
            if (box != null)
                (n.WidthPx, n.HeightPx) = box(n);
            Measure(n);
        }

        // A stack at its place; any other node at the stack under it nearest its divisions' median (latitude, and longitude unwrapped about the
        // first division's: the dateline), by the great circle, the smaller key on a tie.
        private static void Anchor(PlateNode n)
        {
            if (n.Level == PlateNode.Stack)
            {
                (n.Lat, n.Lon) = (n.Leaves[0].Lat, n.Leaves[0].Lon);
                return;
            }
            double lon0 = n.Leaves[0].Lon;
            double medLat = Median(n.Leaves.Select(l => l.Lat)), medLon = lon0 + Median(n.Leaves.Select(l => GeoPoint.Lon180(l.Lon - lon0)));
            PlateNode best = null;
            double nearest = double.MaxValue;
            foreach (PlateNode s in StacksUnder(n))
            {
                double d = GlobeFraming.Distance(medLat, medLon, s.Lat, s.Lon);
                if (d < nearest - 1e-12 || Math.Abs(d - nearest) <= 1e-12 && string.CompareOrdinal(s.Key, best.Key) < 0)
                    (best, nearest) = (s, d);
            }
            (n.Lat, n.Lon) = (best.Lat, best.Lon);
        }

        private static IEnumerable<PlateNode> StacksUnder(PlateNode n)
        {
            if (n.Level == PlateNode.Stack)
                yield return n;
            else
                foreach (PlateNode child in n.Children)
                    foreach (PlateNode s in StacksUnder(child))
                        yield return s;
        }

        private static double Median(IEnumerable<double> values)
        {
            List<double> sorted = values.OrderBy(v => v).ToList();
            int m = sorted.Count / 2;
            return sorted.Count % 2 == 1 ? sorted[m] : (sorted[m - 1] + sorted[m]) / 2;
        }

        // Its children's places on its own tangent plane (radians): the pixels a radian at which every pair stands a box apart across or up
        // (the larger of the pairs' needs), and the farthest child from its anchor. Two at one place stand side by side (a row: no need).
        private static void Measure(PlateNode n)
        {
            n.Need = 0;
            n.Spread = 0;
            int k = n.Children.Count;
            if (k == 0)
                return;
            var c = new GlobeFraming.Centre(n.Lat, n.Lon);
            var xs = new double[k];
            var ys = new double[k];
            for (int i = 0; i < k; i++)
            {
                GlobeFraming.Project(c, n.Children[i].Lat, n.Children[i].Lon, out xs[i], out ys[i]);
                n.Spread = Math.Max(n.Spread, GlobeFraming.Distance(n.Lat, n.Lon, n.Children[i].Lat, n.Children[i].Lon));
            }
            if (k == 1)
                return;
            for (int i = 0; i < k; i++)
                for (int j = i + 1; j < k; j++)
                {
                    double dx = Math.Abs(xs[i] - xs[j]), dy = Math.Abs(ys[i] - ys[j]);
                    if (dx < 1e-12 && dy < 1e-12)
                        continue;
                    // (Up: the north one's box hangs HeightPx - PitchY / 2 under its point, the south one's PitchY / 2
                    // over its own: the north plate's whole height apart (a named plate hangs lower).)
                    // (In general: the north one's box under its point (HeightPx - TopPx) and the south one's over its own
                    // (TopPx).)
                    PlateNode a = n.Children[i], b = n.Children[j];
                    double across = (a.WidthPx + b.WidthPx) / 2, up = ys[i] >= ys[j] ? a.HeightPx - a.TopPx + b.TopPx : b.HeightPx - b.TopPx + a.TopPx;
                    double need = Math.Min(dx > 1e-12 ? across / dx : double.PositiveInfinity, dy > 1e-12 ? up / dy : double.PositiveInfinity);
                    n.Need = Math.Max(n.Need, need);
                }
        }

        // --- The cut and the layout ------------------------------------------------------------------------------------------------------

        // A plane the plates are laid out on: the screen's (the orthographic projection about the view's centre, `Screen`) or a far front's own
        // tangent plane at MinSqueeze; its pixels a radian.
        private sealed class Plane
        {
            public GlobeFraming.Centre Centre;
            public double Scale;
            public bool Screen;
            // (Every box placed on it: a plate's with its root (its side's front), a block's with none.)
            public readonly Dictionary<long, List<(double X0, double Y0, double X1, double Y1, PlateNode Root)>> Grid = new Dictionary<long, List<(double, double, double, double, PlateNode)>>();

            public bool Project(double lat, double lon, out double x, out double y)
            {
                bool near = GlobeFraming.Project(Centre, lat, lon, out x, out y);
                (x, y) = (x * Scale, -y * Scale);
                return near;
            }

            public bool Unproject(double x, double y, out double lat, out double lon) => GlobeFraming.Unproject(Centre, x / Scale, -y / Scale, out lat, out lon);
        }

        // The plates for the view about (centreLat, centreLon) at `pxPerRadian` (the map's ViewTransform.Scale times the Earth's radius), the
        // blocks (base icons, key-city dots: their place and box in px) kept clear. `sameStep`: the hour's cut at an unchanged zoom and centre
        // (the hysteresis and the daily limit hold); false (a zoom step, a pan settled): the plain cut, the states remembered from it.
        public List<PlacedPlate> Cut(IReadOnlyList<PlateNode> roots, double centreLat, double centreLon, double pxPerRadian,
                                     IReadOnlyList<(double Lat, double Lon, double W, double H)> blocks, DateTime now, bool sameStep)
        {
            if (!sameStep)
            {
                _split.Clear();
                _changed.Clear();
            }
            Dictionary<PlateNode, (Plane Plane, double Scale)> planes = Planes(roots, centreLat, centreLon, pxPerRadian);
            List<PlateNode> drawn = Choose(roots, planes, sameStep ? _split : null, null);
            List<PlacedPlate> placed = Lay(drawn, planes, blocks);
            Dictionary<string, bool> states = States(roots, placed);
            if (sameStep && _split.Count > 0)
            {
                HashSet<string> held = null;
                foreach (PlateNode root in roots)
                    if (Differs(root, states) && _changed.TryGetValue(root.Key, out DateTime day) && day == now.Date)
                        (held ??= new HashSet<string>(StringComparer.Ordinal)).Add(root.Key);
                if (held != null)
                {
                    Held += held.Count;
                    drawn = Choose(roots, planes, _split, held);
                    placed = Lay(drawn, planes, blocks);
                    states = States(roots, placed);
                }
                foreach (PlateNode root in roots)
                    if (Differs(root, states))
                    {
                        _changed[root.Key] = now.Date;
                        Changes++;
                    }
            }
            _split.Clear();
            foreach (var entry in states)
                _split[entry.Key] = entry.Value;
            return placed;
        }

        // Each root's plane and the cut's pixels a radian for it: on the screen's plane while its anchor's z is at least MinSqueeze (the cut
        // at that z's squeeze), else on its own tangent plane at MinSqueeze.
        private static Dictionary<PlateNode, (Plane, double)> Planes(IReadOnlyList<PlateNode> roots, double centreLat, double centreLon, double pxPerRadian)
        {
            var screen = new Plane { Centre = new GlobeFraming.Centre(centreLat, centreLon), Scale = pxPerRadian, Screen = true };
            var planes = new Dictionary<PlateNode, (Plane, double)>();
            foreach (PlateNode root in roots)
            {
                double z = Math.Cos(GlobeFraming.Distance(centreLat, centreLon, root.Lat, root.Lon));
                planes[root] = z >= MinSqueeze ? (screen, pxPerRadian * Math.Min(1, z))
                    : (new Plane { Centre = new GlobeFraming.Centre(root.Lat, root.Lon), Scale = pxPerRadian * MinSqueeze }, pxPerRadian * MinSqueeze);
            }
            return planes;
        }

        // The nodes drawn: from each root down, a node split while its children fit at its root's scale (see the class); `prev` the last
        // states (the hysteresis), `held` the roots kept as they were (every known node at its last state).
        private static List<PlateNode> Choose(IReadOnlyList<PlateNode> roots, Dictionary<PlateNode, (Plane Plane, double Scale)> planes, Dictionary<string, bool> prev, HashSet<string> held)
        {
            var drawn = new List<PlateNode>();
            foreach (PlateNode root in roots)
            {
                double s = planes[root].Scale;
                bool hold = held != null && held.Contains(root.Key);
                void Walk(PlateNode n)
                {
                    bool split;
                    if (n.Level == PlateNode.Stack || n.Children.Count == 0)
                        split = false;
                    else if (n.Children.Count == 1)
                        split = true;
                    else if (prev != null && prev.TryGetValue(n.Key, out bool was))
                        split = hold ? was : was ? s >= n.Need : s >= n.Need * SplitMargin;
                    else
                        split = s >= n.Need;
                    if (!split)
                        drawn.Add(n);
                    else
                        foreach (PlateNode child in n.Children)
                            Walk(child);
                }
                Walk(root);
            }
            return drawn;
        }

        // The drawn nodes laid out (see the class): passes until none fails, a failed plate's parent drawn in place of everything under it.
        // ((Contact fronts must not collapse into two front plates on top of each other.) A plate fails, and merges up, only
        // when every offset hits a plate of its own side's front (its root); the other side's plates, another front's and the blocks never
        // merge it: it takes the first offset clear of everything, else the one clear of its own front with the least overlap of the others,
        // and is marked Overlaps. Along a front in contact the two sides' plates stand a cell apart, nearer than any offset can clear: before,
        // each side collapsed to one whole-front plate there, against "as soon as there is room".)
        private List<PlacedPlate> Lay(List<PlateNode> drawn, Dictionary<PlateNode, (Plane Plane, double Scale)> planes, IReadOnlyList<(double Lat, double Lon, double W, double H)> blocks)
        {
            Collapses = 0;
            drawn = new List<PlateNode>(drawn);
            for (int pass = 0; ; pass++)
            {
                bool last = pass >= MaxPasses - 1;
                var placed = new List<PlacedPlate>(drawn.Count);
                var failed = new List<PlateNode>();
                var names = new List<(PlacedPlate, Plane, double, double)>();
                foreach (Plane p in planes.Values.Select(v => v.Plane).Distinct())
                {
                    p.Grid.Clear();
                    if (p.Screen && blocks != null)
                        foreach (var (lat, lon, w, h) in blocks)
                            if (p.Project(lat, lon, out double bx, out double by))
                                Add(p, (bx - w / 2, by - h / 2, bx + w / 2, by + h / 2), null);
                }
                // (Plates of one place side by side: each its share of a row, centred on the place.)
                var rows = new Dictionary<(Plane, double, double), List<PlateNode>>();
                foreach (PlateNode n in drawn)
                {
                    var key = (planes[n.Root].Plane, n.Lat, n.Lon);
                    if (!rows.TryGetValue(key, out List<PlateNode> row))
                        rows[key] = row = new List<PlateNode>();
                    row.Add(n);
                }
                var nudge = new Dictionary<PlateNode, double>();
                foreach (List<PlateNode> row in rows.Values)
                {
                    row.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                    double x = -row.Sum(r => r.WidthPx) / 2;
                    foreach (PlateNode r in row)
                    {
                        nudge[r] = x + r.WidthPx / 2;
                        x += r.WidthPx;
                    }
                }
                foreach (PlateNode n in drawn.OrderByDescending(n => n.Level).ThenByDescending(n => n.Size).ThenBy(n => n.Key, StringComparer.Ordinal))
                {
                    Plane plane = planes[n.Root].Plane;
                    if (!plane.Project(n.Lat, n.Lon, out double ax, out double ay))
                    {
                        placed.Add(new PlacedPlate { Node = n, Lat = n.Lat, Lon = n.Lon });
                        continue;
                    }
                    ax += nudge[n];
                    PlateNode root = n.Root;
                    // (The first offset clear of everything; else the first clear of its own front with the least overlap of the rest. An offset
                    // whose place is off the disc (no latitude to give it) is passed over.)
                    double bestX = 0, bestY = 0, bestLat = 0, bestLon = 0, least = double.PositiveInfinity;
                    bool ownHit = false;
                    foreach (var offset in Offsets)
                    {
                        var (ox, oy) = Offset(n, offset);
                        var box = Box(n, ax + ox, ay + oy);
                        double other = Overlap(plane, box, root, out bool own);
                        ownHit |= own;
                        if (own || other >= least || !plane.Unproject(ax + ox, ay + oy, out double lat, out double lon))
                            continue;
                        (bestX, bestY, bestLat, bestLon, least) = (ax + ox, ay + oy, lat, lon, other);
                        if (other <= 0)
                            break;
                    }
                    if (!double.IsPositiveInfinity(least))
                    {
                        Add(plane, Box(n, bestX, bestY), root);
                        placed.Add(new PlacedPlate { Node = n, Lat = bestLat, Lon = bestLon, Overlaps = least > 0, Laid = true });
                        if (n.NameWidthPx > 0)
                            names.Add((placed[placed.Count - 1], plane, bestX, bestY));
                    }
                    // (No offset hit its own front, all were off the disc (at the limb): left at its anchor, marked Overlaps, never
                    // merged up for that.)
                    else if (!ownHit || Collapsible(n) == null || last)
                    {
                        Add(plane, Box(n, ax, ay), root);
                        placed.Add(Placed(n, plane, ax, ay, true));
                        if (n.NameWidthPx > 0)
                            names.Add((placed[placed.Count - 1], plane, ax, ay));
                    }
                    else
                        failed.Add(n);
                }
                if (failed.Count == 0)
                {
                    // (Each named plate's name drawn only when its line is clear of every other box (plates of any side,
                    // blocks): never a name cut by a neighbour or written over a base's.)
                    // (A name shown keeps its line: the names after it see it, so no two names are written over each other.)
                    foreach (var (p, plane, x, y) in names)
                    {
                        var box = NameBox(p.Node, x, y);
                        if (p.NameShown = Clear(plane, box))
                            Add(plane, box, null);
                    }
                    return placed;
                }
                // (The highest first; one under a node already drawn this pass is covered by it. Climbed to the first ancestor of
                // more than one child: the parents of one child would stand at the same place and fail again.)
                foreach (PlateNode parent in failed.Select(Collapsible).Distinct().OrderByDescending(p => p.Level).ThenBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (drawn.Any(d => ReferenceEquals(d, parent) || parent.Under(d)))
                        continue;
                    drawn.RemoveAll(d => d.Under(parent));
                    drawn.Add(parent);
                    Collapses++;
                }
            }
        }

        private static (double X0, double Y0, double X1, double Y1) Box(PlateNode n, double x, double y) =>
            (x - n.WidthPx / 2, y - n.TopPx, x + n.WidthPx / 2, y - n.TopPx + n.HeightPx);

        // (A named plate's name line under its box, centred.)
        private static (double X0, double Y0, double X1, double Y1) NameBox(PlateNode n, double x, double y) =>
            (x - n.NameWidthPx / 2, y - n.TopPx + n.HeightPx, x + n.NameWidthPx / 2, y - n.TopPx + n.HeightPx + n.NameHeightPx);

        // (The offsets scaled to the node's box: they were made for the 44 x 30 pitch.)
        private static (double X, double Y) Offset(PlateNode n, (double X, double Y) o) => (o.X * n.WidthPx / PitchX, o.Y * n.HeightPx / PitchY);

        private static PlacedPlate Placed(PlateNode n, Plane plane, double x, double y, bool overlaps)
        {
            if (!plane.Unproject(x, y, out double lat, out double lon))
                (lat, lon) = (n.Lat, n.Lon);
            return new PlacedPlate { Node = n, Lat = lat, Lon = lon, Overlaps = overlaps, Laid = true };
        }

        private static IEnumerable<long> Cells((double X0, double Y0, double X1, double Y1) b)
        {
            long cx0 = (long)Math.Floor(b.X0 / GridPx), cx1 = (long)Math.Floor(b.X1 / GridPx), cy0 = (long)Math.Floor(b.Y0 / GridPx), cy1 = (long)Math.Floor(b.Y1 / GridPx);
            for (long cx = cx0; cx <= cx1; cx++)
                for (long cy = cy0; cy <= cy1; cy++)
                    yield return cx * 1_000_003L + cy;
        }

        // The node a failed plate merges into: its first ancestor of more than one child (null: none, a root).
        private static PlateNode Collapsible(PlateNode n)
        {
            PlateNode p = n.Parent;
            while (p != null && p.Children.Count == 1 && p.Parent != null)
                p = p.Parent;
            return p;
        }

        private static void Add(Plane p, (double X0, double Y0, double X1, double Y1) b, PlateNode root)
        {
            foreach (long cell in Cells(b))
            {
                if (!p.Grid.TryGetValue(cell, out var list))
                    p.Grid[cell] = list = new List<(double, double, double, double, PlateNode)>();
                list.Add((b.X0, b.Y0, b.X1, b.Y1, root));
            }
        }

        // The area of `b` under boxes of other roots and blocks (each counted once), and whether it touches a box of its own root.
        private static double Overlap(Plane p, (double X0, double Y0, double X1, double Y1) b, PlateNode root, out bool own)
        {
            const double Eps = 1e-6;
            own = false;
            double area = 0;
            HashSet<(double, double, double, double, PlateNode)> seen = null;
            foreach (long cell in Cells(b))
                if (p.Grid.TryGetValue(cell, out var list))
                    foreach (var o in list)
                    {
                        if (!(b.X0 < o.X1 - Eps && o.X0 < b.X1 - Eps && b.Y0 < o.Y1 - Eps && o.Y0 < b.Y1 - Eps))
                            continue;
                        if (o.Root != null && ReferenceEquals(o.Root, root))
                        {
                            own = true;
                            return area;
                        }
                        if ((seen ??= new HashSet<(double, double, double, double, PlateNode)>()).Add(o))
                            area += (o.Root == null ? BlockWeight : 1) * (Math.Min(b.X1, o.X1) - Math.Max(b.X0, o.X0)) * (Math.Min(b.Y1, o.Y1) - Math.Max(b.Y0, o.Y0));
                    }
            return area;
        }

        // Whether `b` touches no box placed on the plane.
        private static bool Clear(Plane p, (double X0, double Y0, double X1, double Y1) b)
        {
            const double Eps = 1e-6;
            foreach (long cell in Cells(b))
                if (p.Grid.TryGetValue(cell, out var list))
                    foreach (var o in list)
                        if (b.X0 < o.X1 - Eps && o.X0 < b.X1 - Eps && b.Y0 < o.Y1 - Eps && o.Y0 < b.Y1 - Eps)
                            return false;
            return true;
        }

        // (A tree's boxes set again (a plate size changed with the settled zoom: PlateSizes) and its Needs worked out
        // anew, its grouping and anchors as they were: cheaper than a new tree.)
        public static void Remeasure(IEnumerable<PlateNode> roots, Action<PlateNode> box)
        {
            void Walk(PlateNode n)
            {
                foreach (PlateNode child in n.Children)
                    Walk(child);
                box(n);
                Measure(n);
            }
            foreach (PlateNode root in roots)
                Walk(root);
        }

        // Every node on or above the cut: true split, false drawn (nodes under a drawn one are not kept: their plain rule again next time).
        private static Dictionary<string, bool> States(IReadOnlyList<PlateNode> roots, List<PlacedPlate> placed)
        {
            var drawn = new HashSet<PlateNode>(placed.Select(p => p.Node));
            var states = new Dictionary<string, bool>(StringComparer.Ordinal);
            void Walk(PlateNode n)
            {
                if (n.Level == PlateNode.Stack)
                    return;
                bool split = !drawn.Contains(n);
                states[n.Key] = split;
                if (split)
                    foreach (PlateNode child in n.Children)
                        Walk(child);
            }
            foreach (PlateNode root in roots)
                Walk(root);
            return states;
        }

        // Whether a root's front changed: a node known before now split where it was drawn, or drawn where it was split.
        private bool Differs(PlateNode root, Dictionary<string, bool> states)
        {
            foreach (var entry in states)
                if (entry.Key.StartsWith(root.Key + "|", StringComparison.Ordinal) || entry.Key == root.Key)
                    if (_split.TryGetValue(entry.Key, out bool was) && was != entry.Value)
                        return true;
            return false;
        }

        // ((Land unit plates) The tests' look at the remembered states.)
        internal IReadOnlyDictionary<string, bool> Remembered => _split;
    }
}
