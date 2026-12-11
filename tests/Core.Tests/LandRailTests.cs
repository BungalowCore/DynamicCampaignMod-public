using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework I2/I3: the railway lines simple with some nodes rather than the real data)
// The rail network (Sim/Fronts/LandRail): every campaign's rail loads and is validated; at the start the rail starves (about) nothing; a cut
// junction starves the cells beyond it and not those before; a node the enemy takes is cut until retaken; a cut repairs itself after its
// seeded 24-48 h; a network with no port or source of a side keeps the H rule (the islands); the cuts round-trip in the save; the AI's choice
// is capped and only where it starves a front; the supply step stays cheap.
internal static class LandRailTests
{
    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial" };

    private static LandFronts Land(string folder) => LandFrontTests.LandOf(LandFrontTests.NewState(folder));

    // The rail's count stands for the hour it was made in and turns on the hour: the land step at H:00 reads this hour's lanes, not the last's.
    public static void TheRailsCountTurnsOnTheHour()
    {
        CampaignState state = LandFrontTests.NewState("east_asia_1985");
        double value = 0.5;
        LandFronts land = LandFrontTests.LandOf(state, (side, port) => value);
        land.Update();
        LandRail rail = land.Rail;
        DateTime hour = LandFronts.Hour(state.Now);
        List<double> Worth(DateTime at)
        {
            state.Now = at;
            rail.AiTargets("red", 1);
            return state.Fronts.RailCounts["blue"].Worth.ToList();
        }
        List<double> counted = Worth(hour.AddMinutes(5));
        value = 0.8;
        Assert.True(Worth(hour.AddMinutes(59)).SequenceEqual(counted), "within the hour: as counted");
        Assert.True(!Worth(hour.AddHours(1)).SequenceEqual(counted), "on the hour: this hour's lanes");
    }

    // (I2/I3: capturing ground never cuts your own supply; Central Front seed 47: red took Munich, whose only track
    // runs to blue Frankfurt, and 8-14 red cells starved) A 3:1 Pact offensive on the Central Front and the KPA's in Korea, every seed of the
    // tempo test: the attacker, advancing over the enemy's rail, never has ground the rail starves; and a taken dead-end node is no anchor.
    public static void TakingANodeNeverStarvesTheTaker()
    {
        foreach (var (folder, region) in new[] { ("atlantic_1972_hold_the_gap", "central_front"), ("east_asia_1985", "korea") })
            foreach (int seed in new[] { 0, 11, 23, 47 })
            {
                int hours = 0, taken = 0;
                LandCombatTests.Collapse(folder, region, "red", 3, most: 10, seed: seed, watch: (hour, land) =>
                {
                    if (hour % 3 != 0)
                        return;
                    hours++;
                    int red = land.SideIndex("red");
                    LandRail r = land.Rail;
                    taken = Math.Max(taken, Enumerable.Range(0, r.Nodes.Count).Count(n => r.NodeCell[n] >= 0 && land.Owner[r.NodeCell[n]] == red && land.CountrySide[r.NodeCell[n]] != red));
                    string note = FrontReadout.RailNote(land, region, "red");
                    Assert.True(note == null, $"{region} seed {seed} hour {hour}: the attacker starved by the rail ({note})");
                });
                Console.WriteLine($"    {region} seed {seed}: {hours} looks, the attacker never starved; up to {taken} enemy nodes taken");
            }
    }

    // (The Fronts panel and line tooltip say when a front's supply is cut by rail) A collapse in Korea and
    // on the Central Front at 3 to 1, a blue junction or depot of the front struck on its first day (the first whose cut starves blue's
    // ground there): the note names the cut ("rail cut at Daejeon (31 h)"), and whatever the rail starves on the way afterwards, its note
    // names a break (a node or a track), and the war goes on.
    public static void ACollapseTellsWhereTheRailIsCut()
    {
        int told = 0, struck = 0;
        foreach (var (folder, region, seed) in new[] { ("atlantic_1972_hold_the_gap", "central_front", 47), ("east_asia_1985", "korea", 11) })
            LandCombatTests.Collapse(folder, region, "red", 3, most: 12, seed: seed, watch: (hour, land) =>
            {
                if (hour == 12)
                {
                    LandRail r = land.Rail;
                    int blue = land.SideIndex("blue");
                    foreach (int n in Enumerable.Range(0, r.Nodes.Count).Where(n => r.IsTarget(n) && land.Owner[r.NodeCell[n]] == blue).OrderBy(n => r.Nodes[n].id, StringComparer.Ordinal))
                    {
                        r.Cut(r.Nodes[n].id);
                        string note = FrontReadout.RailNote(land, region, "blue");
                        if (note != null)
                        {
                            Console.WriteLine($"    {region} hour 12: {r.Nodes[n].name} struck: {note}");
                            Assert.True(note.StartsWith($"rail cut at {r.Nodes[n].name} ("), $"{region}: the note names the struck node ({note})");
                            struck++;
                            break;
                        }
                        r.Uncut(r.Nodes[n].id);
                    }
                }
                if (hour % 24 != 0)
                    return;
                var parts = new List<string>();
                foreach (string side in land.Sides)
                {
                    string note = FrontReadout.RailNote(land, region, side);
                    if (note != null)
                    {
                        Assert.True(note.StartsWith("rail cut at ") || note.StartsWith("rail cut between ") || note.StartsWith("no rail link"), $"{region}: the note names a break ({note})");
                        told++;
                    }
                    parts.Add($"{side} {land.HeldIn(region, side)} cells{(note == null ? "" : $", {note}")}");
                }
                Console.WriteLine($"    {region} day {hour / 24}: {string.Join("; ", parts)}");
            });
        Assert.True(struck == 2 && told > 0, $"a strike starving blue's ground on each front ({struck}), told");
    }

    // The cells of a side the rail starves now (its group would supply them).
    private static List<int> Starved(LandFronts land, int side) =>
        Enumerable.Range(0, land.Map.Cells.Count).Where(i => land.Owner[i] == side && land.Rail.Starved(i, side)).ToList();

    private static List<int> StarvedAll(LandFronts land) =>
        Enumerable.Range(0, land.Sides.Length).SelectMany(s => Starved(land, s)).ToList();

    // A cut forgotten at once (its time run out, pruned).
    private static void Repair(LandFronts land, CampaignState state, string id)
    {
        state.Fronts.RailCuts[id] = state.Now;
        land.Rail.Prune();
    }

    // Every campaign's rail loads (CampaignDefinition validates it at load): nodes, links over known nodes, each node on a land cell, its
    // targets junctions and depots (never a bend), the counts printed.
    public static void EveryCampaignsRailLoads()
    {
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = LandFrontTests.Definition(folder);
            RailDefinition rail = definition.landWar?.rail;
            Assert.True(rail != null && rail.nodes.Count > 0 && rail.links.Count > 0, $"{folder}: a rail network");
            Assert.True(rail.links.All(l => rail.Node(l[0]) != null && rail.Node(l[1]) != null && l[0] != l[1]), $"{folder}: the links join known nodes");
            LandFronts land = Land(folder);
            LandRail r = land.Rail;
            var off = Enumerable.Range(0, r.Nodes.Count).Where(n => r.NodeCell[n] < 0).Select(n => r.Nodes[n].id).ToList();
            Assert.True(off.Count == 0, $"{folder}: every node on a land cell ({string.Join(", ", off)})");
            // (Seoul's port on the rail: Incheon, a port node on a coastal cell joined to Seoul.)
            if (!folder.StartsWith("atlantic") && !folder.StartsWith("black_sea"))
                Assert.True(r.IndexOf("incheon") is int incheon && incheon >= 0 && r.NodeCell[incheon] >= 0 && land.Map.Cells[r.NodeCell[incheon]].Coast
                            && r.NodeNext[incheon].Any(x => r.Nodes[x.Node].id == "seoul"), $"{folder}: Incheon a port on the coast, joined to Seoul");
            var targets = Enumerable.Range(0, r.Nodes.Count).Where(r.IsTarget).ToList();
            Assert.True(targets.Count > 0 && targets.All(n => !r.Nodes[n].bend), $"{folder}: targets, no bend among them");
            Assert.True(targets.All(n => r.Nodes[n].kind == RailNodeDefinition.Junction || r.Nodes[n].kind == RailNodeDefinition.Depot || r.Degree[n] >= 3), $"{folder}: targets are junctions and depots");
            Console.WriteLine($"    {folder}: {r.Nodes.Count} nodes ({r.Nodes.Count(n => n.bend)} bends), {r.Tracks.Count} tracks, {targets.Count} targets, "
                              + $"{r.Network.Distinct().Count()} networks; the land war opened in {land.BuildMs} ms");
        }
    }

    // (Full HoI4 rail) Every link runs over a chain of neighbouring cells from its one node's cell to the other's, no link
    // twice as long as the straight line, and none of those whose two ends one side holds crosses the other side's ground at the start.
    public static void EveryLinkRunsOverLand()
    {
        foreach (string folder in Playable)
        {
            LandFronts land = Land(folder);
            LandRail r = land.Rail;
            var links = r.Tracks.Where(t => t.Kind == null).ToList();
            var none = links.Where(t => t.Cells == null).Select(t => $"{r.Nodes[t.A].id}-{r.Nodes[t.B].id}").ToList();
            Assert.True(none.Count == 0, $"{folder}: links over no land: {string.Join(", ", none)}");
            var far = new List<string>();
            var cut = new List<string>();
            foreach (LandRail.Track t in links)
            {
                Assert.True(t.Cells[0] == r.NodeCell[t.A] && t.Cells[t.Cells.Length - 1] == r.NodeCell[t.B], $"{folder}: a chain ends at its nodes");
                for (int i = 1; i < t.Cells.Length; i++)
                    Assert.True(land.Map.Cells[t.Cells[i - 1]].Neighbours.Contains(land.Map.Cells[t.Cells[i]]), $"{folder}: a chain of neighbours");
                double along = 0, straight = GeoPoint.DistanceNm(land.Map.Cells[t.Cells[0]].Centre, land.Map.Cells[t.Cells[t.Cells.Length - 1]].Centre);
                for (int i = 1; i < t.Cells.Length; i++)
                    along += GeoPoint.DistanceNm(land.Map.Cells[t.Cells[i - 1]].Centre, land.Map.Cells[t.Cells[i]].Centre);
                if (along > 2 * straight + 30)
                    far.Add($"{r.Nodes[t.A].id}-{r.Nodes[t.B].id} {along:0}/{straight:0} nm");
                byte a = land.StartOwner[t.Cells[0]];
                if (a == land.StartOwner[t.Cells[t.Cells.Length - 1]] && t.Cells.Any(c => land.StartOwner[c] != a))
                    cut.Add($"{r.Nodes[t.A].id}-{r.Nodes[t.B].id}");
            }
            Console.WriteLine($"    {folder}: {links.Count} links, {links.Sum(t => t.Cells.Length)} cells; detours: {string.Join(", ", far)}; cut at the start: {string.Join(", ", cut)}");
            Assert.True(far.Count == 0, $"{folder}: detours: {string.Join(", ", far)}");
            Assert.True(cut.Count == 0, $"{folder}: cut at the start: {string.Join(", ", cut)}");
        }
    }

    // (Rounded, hex to hex) A track's drawn line starts and ends on its nodes' hexes,
    // keeps within a hex of its chain, and has fewer sharp corners than the chain's zigzag.
    public static void TheDrawnTrackIsSmoothAndStaysOnItsHexes()
    {
        foreach (string folder in Playable)
        {
            LandFronts land = Land(folder);
            LandRail r = land.Rail;
            int chainCorners = 0, lineCorners = 0;
            foreach (LandRail.Track t in r.Tracks.Where(t => t.Cells != null && t.Cells.Length > 2))
            {
                List<GeoPoint> line = r.TrackLine(t);
                List<GeoPoint> chain = t.Cells.Select(c => land.Map.Cells[c].Centre).ToList();
                Assert.True(GeoPoint.DistanceNm(line[0], chain[0]) < 1 && GeoPoint.DistanceNm(line[line.Count - 1], chain[chain.Count - 1]) < 1, $"{folder}: its ends on its nodes");
                foreach (GeoPoint p in line)
                    Assert.True(chain.Min(c => GeoPoint.DistanceNm(p, c)) < 20, $"{folder}: {r.Nodes[t.A].id}-{r.Nodes[t.B].id} leaves its hexes at {p.Lat:0.00},{p.Lon:0.00}");
                chainCorners += Corners(chain);
                lineCorners += Corners(line);
            }
            Console.WriteLine($"    {folder}: corners over 30 degrees: chains {chainCorners}, drawn {lineCorners}");
            Assert.True(lineCorners < chainCorners / 4, $"{folder}: {lineCorners} sharp corners drawn, {chainCorners} in the chains");
        }
    }

    // (A drawn rail line is smoothed) Tracks meeting at a bend draw as one line, no sharp corner at the bend,
    // ends on the two stations; every track still has its own line once. ((The new start) The campaign has bends of its own
    // now: the link replaced by two through a new bend draws as many lines as the campaign's rail drew before, not one per track less one.)
    public static void ALineThroughBendsIsDrawnAsOne()
    {
        const string folder = "atlantic_1972_hold_the_gap";
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(folder));
        int drawnBefore = LandFrontTests.LandOf(StateFactory.Create(definition, new FixedCatalog(), new StartOptions { NewRules = true })).Rail.DrawnLines().Count;
        RailDefinition rail = definition.landWar.rail;
        RailNodeDefinition a = rail.Node("frankfurt"), b = rail.Node("bonn");
        rail.links.RemoveAll(l => l.Contains("frankfurt") && l.Contains("bonn"));
        var bend = new RailNodeDefinition { id = "test_bend", name = "bend", kind = RailNodeDefinition.Junction, bend = true, lat = 50.7, lon = 8.0, country = a.country, theatre = a.theatre };
        rail.nodes.Add(bend);
        rail.links.Add(new[] { "frankfurt", bend.id });
        rail.links.Add(new[] { bend.id, "bonn" });
        LandRail r = LandFrontTests.LandOf(StateFactory.Create(definition, new FixedCatalog(), new StartOptions { NewRules = true })).Rail;
        List<List<GeoPoint>> lines = r.DrawnLines();
        GeoPoint start = r.NodePlace(r.IndexOf("frankfurt")), end = r.NodePlace(r.IndexOf("bonn"));
        bool Joins(List<GeoPoint> l, GeoPoint p, GeoPoint q) => GeoPoint.DistanceNm(l[0], p) < 1 && GeoPoint.DistanceNm(l[l.Count - 1], q) < 1;
        List<GeoPoint> whole = lines.Single(l => Joins(l, start, end) || Joins(l, end, start));
        Assert.True(Corners(whole) == 0, $"{Corners(whole)} sharp corners on the line through the bend");
        Assert.True(lines.Count == drawnBefore, $"{lines.Count} lines through the new bend, {drawnBefore} before it");
    }

    private static int Corners(List<GeoPoint> line)
    {
        int corners = 0;
        for (int i = 1; i + 1 < line.Count; i++)
        {
            double turn = Math.Abs(GeoPoint.Lon180(GeoPoint.BearingDeg(line[i - 1], line[i]) - GeoPoint.BearingDeg(line[i], line[i + 1])));
            if (turn > 30)
                corners++;
        }
        return corners;
    }

    // (Full HoI4 rail) One enemy hex anywhere on a track, its ends still held, cuts it: the nodes beyond it fall out of the
    // track's rail piece; the hex retaken, the track carries again.
    public static void OneEnemyHexOnATrackCutsIt()
    {
        const string folder = "atlantic_1972_hold_the_gap";
        LandFronts land = Land(folder);
        LandRail r = land.Rail;
        LandRail.Track track = r.Tracks.First(t => t.Kind == null && t.Cells.Length > 6 && land.Owner[t.Cells[0]] == land.Owner[t.Cells[t.Cells.Length - 1]] && t.Cells.All(c => land.Owner[c] == land.Owner[t.Cells[0]]));
        int side = land.Owner[track.Cells[0]], middle = track.Cells[track.Cells.Length / 2];
        Assert.True(r.Carries(track, side), "the track carries at the start");
        byte enemy = (byte)(1 - side);
        land.Owner[middle] = enemy;
        Assert.True(!r.Carries(track, side), "one enemy hex cuts it");
        land.Owner[middle] = (byte)side;
        Assert.True(r.Carries(track, side), "retaken, it carries again");
    }

    // (The brief: "how many cells starve at the start in each campaign. It should be about none") At the start the rail starves (almost) no
    // cell its group supplies, and lowers few; the numbers printed.
    public static void AtTheStartTheRailStarvesAboutNothing()
    {
        foreach (string folder in Playable)
        {
            LandFronts land = Land(folder);
            int cells = land.Map.Cells.Count, railed = 0, lowered = 0;
            var starved = new List<int>();
            for (int i = 0; i < cells; i++)
            {
                int side = land.Owner[i];
                if (side == LandFronts.None || !land.Rail.Railed(i, side))
                    continue;
                railed++;
                double group = land.GroupSupplyOf(i), now = land.SupplyAt(i, side);
                if (group > 0 && now <= 0)
                    starved.Add(i);
                else if (now < group - 1e-9)
                    lowered++;
            }
            string where = string.Join("; ", starved.GroupBy(i => land.Map.Cells[i].Country + "/" + land.Sides[land.Owner[i]]).Select(g => $"{g.Key} {g.Count()}"));
            Console.WriteLine($"    {folder}: {cells} cells, {railed} on the rail, {starved.Count} starved ({where}), {lowered} lowered");
            foreach (var g in starved.GroupBy(i => land.Map.Cells[i].Country + "/" + land.Sides[land.Owner[i]]))
            {
                int i = g.First();
                LandRail r = land.Rail;
                int near = r.NearNodeOf(i, land.Owner[i]);
                Console.WriteLine($"      {g.Key} e.g. {land.Map.Cells[i].Centre.Lat:0.0},{land.Map.Cells[i].Centre.Lon:0.0}: nearest node "
                                  + (near < 0 ? "none" : $"{r.Nodes[near].id}, cut {r.IsCut(near)}, fed node {r.FedNodeOf(i, land.Owner[i])}"));
            }
            Assert.True(starved.Count <= cells / 200, $"{folder}: about none starved at the start ({starved.Count}: {where})");
        }
    }

    // The blue target node in East Asia whose cut starves the most of blue's cells (the cut repaired again), with that count.
    private static (int Node, int Starved) WorstCut(LandFronts land, CampaignState state, int side)
    {
        LandRail r = land.Rail;
        int best = -1, most = 0;
        for (int n = 0; n < r.Nodes.Count; n++)
        {
            if (!r.IsTarget(n) || land.Owner[r.NodeCell[n]] != side)
                continue;
            r.Cut(r.Nodes[n].id);
            int starved = Starved(land, side).Count;
            Repair(land, state, r.Nodes[n].id);
            if (starved > most)
            {
                most = starved;
                best = n;
            }
        }
        return (best, most);
    }

    // (A cut line (a struck junction) starving the cells beyond) In each campaign the worst cut of a blue junction or depot
    // starves blue's cells beyond it, while the ground at the nodes still fed (its ports and sources) keeps its supply, the cut cells' supply
    // 0 and not their group's; repaired, nothing starves again.
    public static void ACutJunctionStarvesTheCellsBeyondItAndNotThoseBefore()
    {
        foreach (string folder in Playable)
        {
            CampaignState state = LandFrontTests.NewState(folder);
            LandFronts land = LandFrontTests.LandOf(state);
            LandRail r = land.Rail;
            int blue = land.SideIndex("blue");
            var (node, most) = WorstCut(land, state, blue);
            Assert.True(node >= 0 && most > 0, $"{folder}: a cut that starves blue's ground ({most})");
            r.Cut(r.Nodes[node].id);
            List<int> starved = Starved(land, blue);
            Assert.True(starved.Count == most && starved.All(i => land.SupplyAt(i, blue) == 0 && land.GroupSupplyOf(i) > 0), $"{folder}: the starved cells' supply 0, their group's not");
            var fed = Enumerable.Range(0, r.Nodes.Count).Where(n => n != node && r.NodeCell[n] >= 0 && land.Owner[r.NodeCell[n]] == blue && r.FedNodeOf(r.NodeCell[n], blue) >= 0).ToList();
            Assert.True(fed.Count > 0 && fed.All(n => land.SupplyAt(r.NodeCell[n], blue) > 0), $"{folder}: the ground at the fed nodes keeps its supply");
            int group = land.Comp[starved[0]];
            int kept = Enumerable.Range(0, land.Map.Cells.Count).Count(i => land.Owner[i] == blue && land.Comp[i] == group && land.SupplyAt(i, blue) > 0);
            Console.WriteLine($"    {folder}: cutting {r.Nodes[node].name} starves {most} blue cells, {kept} of the same land group keep their supply; {r.CutNote(starved, "blue")?.Text}");
            Assert.True(kept > 0, $"{folder}: the cells before the cut keep their supply");
            Repair(land, state, r.Nodes[node].id);
            Assert.True(Starved(land, blue).Count == 0, $"{folder}: repaired, none starved");
        }
    }

    // (A captured node cut until retaken) A blue node's cell taken by red (of the campaigns', the one whose taking starves the
    // most of blue's ground: its own ground then falls to its neighbours, the line beyond it is cut): blue's ground beyond starves, the
    // note naming it held by the enemy; retaken, none starves.
    public static void ACapturedNodeIsCutUntilRetaken()
    {
        CampaignState state = null;
        LandFronts land = null;
        int node = -1, most = 0;
        foreach (string folder in Playable)
        {
            CampaignState s = LandFrontTests.NewState(folder);
            LandFronts l = LandFrontTests.LandOf(s);
            int b = l.SideIndex("blue");
            for (int n = 0; n < l.Rail.Nodes.Count; n++)
            {
                LandCell at = l.Map.Cells[l.Rail.NodeCell[n]];
                if (l.Owner[at.Index] != b || l.Rail.Nodes[n].source || l.Rail.Nodes[n].baseId != null)
                    continue;
                l.SetOwner(at, "red");
                int count = Starved(l, b).Count;
                l.SetOwner(at, "blue");
                if (count > most)
                {
                    (most, node, state, land) = (count, n, s, l);
                }
            }
        }
        Assert.True(node >= 0, "a node whose taking starves blue's ground beyond it");
        LandRail r = land.Rail;
        int blue = land.SideIndex("blue");
        LandCell cell = land.Map.Cells[r.NodeCell[node]];
        land.SetOwner(cell, "red");
        int starved = Starved(land, blue).Count;
        Console.WriteLine($"    {r.Nodes[node].name} taken by red: {starved} blue cells starved");
        Assert.True(starved > 0 && !r.IsCut(node), $"taken, blue's ground beyond starves ({starved})");
        Assert.True(r.CutNote(Starved(land, blue), "blue")?.Text.Contains("held by the enemy") == true, $"the note: {r.CutNote(Starved(land, blue), "blue")?.Text}");
        land.SetOwner(cell, "blue");
        Assert.True(Starved(land, blue).Count == 0, "retaken, none starved");
    }

    // (A hit cuts the node for about 24-48 h before it repairs itself) A cut lasts a seeded 24-48 h (the same for the same
    // game, node and minute), only targets are cut, the node cut until then and repaired at it (pruned, the version moved on).
    public static void ACutRepairsItselfAfterItsTime()
    {
        CampaignState state = LandFrontTests.NewState("east_asia_1985");
        LandFronts land = LandFrontTests.LandOf(state);
        LandRail r = land.Rail;
        int node = Enumerable.Range(0, r.Nodes.Count).First(r.IsTarget);
        int plain = Enumerable.Range(0, r.Nodes.Count).FirstOrDefault(n => !r.IsTarget(n));
        Assert.True(r.Cut(r.Nodes[plain].id) == null && state.Fronts.RailCuts.Count == 0, "a node that is no target can't be cut");
        DateTime until = r.Cut(r.Nodes[node].id).Value;
        double hours = (until - state.Now).TotalHours;
        Assert.True(hours >= LandRail.CutMinHours && hours <= LandRail.CutMaxHours, $"24-48 h ({hours:0.0})");
        CampaignState other = LandFrontTests.NewState("east_asia_1985");
        Assert.True(LandFrontTests.LandOf(other).Rail.Cut(r.Nodes[node].id) == until, "seeded: the same cut in the same game");
        Assert.True(r.Cut(r.Nodes[node].id) == until, "struck again at once: still cut to the same time");
        state.Now = until.AddMinutes(-1);
        r.Prune();
        Assert.True(r.IsCut(node) && r.RepairedAt(node) == until && r.Describe(node).Contains("repaired in"), "cut until its time");
        int version = r.CutVersion;
        state.Now = until;
        r.Prune();
        Assert.True(!r.IsCut(node) && state.Fronts.RailCuts.Count == 0 && r.CutVersion > version, "repaired at its time");
    }

    // (Islands) A side's ground on a network with no port or source of that side, or on land with no rail at all,
    // keeps the H rule: not on the rail, its supply its group's, cut or not.
    public static void ANetworkWithNoPortOrSourceKeepsTheHRule()
    {
        int fallbacks = 0;
        foreach (string folder in Playable)
        {
            CampaignState state = LandFrontTests.NewState(folder);
            LandFronts land = LandFrontTests.LandOf(state);
            LandRail r = land.Rail;
            var lines = new List<string>();
            for (int n = 0; n < r.Nodes.Count; n++)
            {
                int c = r.NodeCell[n];
                if (c < 0 || land.Owner[c] == LandFronts.None || r.Railed(c, land.Owner[c]))
                    continue;
                int side = land.Owner[c];
                fallbacks++;
                lines.Add($"{r.Nodes[n].id} ({land.Sides[side]})");
                Assert.True(land.SupplyAt(c, side) == land.GroupSupplyOf(c), $"{folder} {r.Nodes[n].id}: the H rule");
                if (r.IsTarget(n))
                {
                    r.Cut(r.Nodes[n].id);
                    Assert.True(land.SupplyAt(c, side) == land.GroupSupplyOf(c), $"{folder} {r.Nodes[n].id}: cut, still the H rule");
                    Repair(land, state, r.Nodes[n].id);
                }
            }
            Console.WriteLine($"    {folder}: nodes on the H rule for their holder: {string.Join(", ", lines)}");
        }
        // (Okinawa: no rail at all.)
        LandFronts east = Land("east_asia_1985");
        LandCell okinawa = east.Map.CellAt(26.33, 127.80) ?? east.Map.NearestCell(26.33, 127.80, 20);
        Assert.True(okinawa != null && !east.Rail.Railed(okinawa.Index, east.Owner[okinawa.Index]), "Okinawa keeps the H rule");
        Assert.True(fallbacks > 0, "some islands keep the H rule");
    }

    // The cuts kept in the save: written and read the same to the byte, the cut node still cut until the same time; an older save without
    // the field reads as none cut.
    public static void TheRailCutsRoundTripInTheSave()
    {
        CampaignState state = LandFrontTests.NewState("east_asia_1985");
        LandFronts land = LandFrontTests.LandOf(state);
        LandRail r = land.Rail;
        int node = Enumerable.Range(0, r.Nodes.Count).First(r.IsTarget);
        DateTime until = r.Cut(r.Nodes[node].id).Value;
        CampaignDefinition definition = LandFrontTests.Definition("east_asia_1985");
        var header = new CampaignSave.Header { CampaignId = definition.Id, CampaignName = definition.name, Name = "rail" };
        string json = CampaignSave.Write(state, header);
        CampaignState loaded = CampaignSave.Read(json, definition, out _, out string refused);
        Assert.True(loaded != null && CampaignSave.Write(loaded, header) == json, $"round trip ({refused})");
        Assert.True(loaded.Fronts.RailCuts.Count == 1 && loaded.Fronts.RailCuts[r.Nodes[node].id] == until, "the cut kept");
        LandRail again = LandFrontTests.LandOf(loaded).Rail;
        Assert.True(again.IsCut(node) && again.RepairedAt(node) == until, "still cut after loading");
        // ((Closed after a hit) The closure kept too.)
        Assert.True(again.ClosedUntil(node) == until.AddHours(LandRail.ClosedAfterRepairHours), "still closed after loading, to the same time");
        string old = System.Text.RegularExpressions.Regex.Replace(json, "\"RailCuts\":\\{[^}]*\\},?", "");
        old = System.Text.RegularExpressions.Regex.Replace(old, "\"RailClosed\":\\{[^}]*\\},?", "");
        Assert.True(old.Length < json.Length && !old.Contains("RailCuts") && !old.Contains("RailClosed"), "the fields found in the save");
        CampaignState older = CampaignSave.Read(old, definition, out _, out refused);
        Assert.True(older != null && older.Fronts.RailCuts.Count == 0 && older.Fronts.RailClosed.Count == 0, $"an older save: none cut, none closed ({refused})");
    }

    // (A naval game in the end) The AI's rail targets: at most the number asked, each an enemy-held target not cut whose cut
    // starves at least AiLeastStarved of the enemy's line cells facing it (checked by cutting it), best first; none at all with no front.
    public static void TheAiPicksFewRailTargetsAndOnlyWhereTheyStarveAFront()
    {
        int picked = 0;
        foreach (string folder in Playable)
            foreach (string side in new[] { "red", "blue" })
            {
                CampaignState state = LandFrontTests.NewState(folder);
                LandFronts land = LandFrontTests.LandOf(state);
                LandRail r = land.Rail;
                int me = land.SideIndex(side);
                var targets = r.AiTargets(side, LandRail.AiMostPerDay);
                Console.WriteLine($"    {folder} {side}: {string.Join(", ", targets.Select(t => $"{t.Node.name} ({t.Starved} line cells)"))}");
                Assert.True(targets.Count <= LandRail.AiMostPerDay, $"{folder} {side}: capped ({targets.Count})");
                Assert.True(targets.Zip(targets.Skip(1), (a, b) => a.Starved >= b.Starved).All(x => x), $"{folder} {side}: best first");
                foreach (var (node, starved) in targets)
                {
                    int n = r.IndexOf(node.id);
                    int enemy = land.Owner[r.NodeCell[n]];
                    Assert.True(r.IsTarget(n) && enemy != me && !r.IsCut(n) && starved >= LandRail.AiLeastStarved, $"{folder} {side} {node.id}: an enemy target");
                    var line = land.ContactCells().Where(i => land.Owner[i] == enemy && land.Next[i].Any(x => land.Owner[x] == me) && land.SupplyAt(i, enemy) > 0).ToList();
                    r.Cut(node.id);
                    int now = line.Count(i => land.SupplyAt(i, enemy) == 0);
                    Repair(land, state, node.id);
                    Assert.True(now == starved, $"{folder} {side} {node.id}: its cut starves {now} line cells ({starved} told)");
                    picked++;
                }
                Assert.True(r.AiTargets(side, 0).Count == 0, "none asked, none");
            }
        Assert.True(picked > 0, "some target somewhere");
    }

    // ((The new start) Hold the Gap's blue Oslo fjord pocket has Oslo as its one fed node: the AI was told a cut there
    // starves 12 line cells, yet the real cut leaves the pocket no fed node, so it falls back to the H rule and starves none.) Every target
    // the AI weighs is told what its real cut does, however many are asked for, in every campaign; and Oslo is no target for red now.
    public static void TheAiIsToldWhatACutOfAGroupsLastFedNodeDoes()
    {
        foreach (string folder in Playable)
            foreach (string side in new[] { "red", "blue" })
            {
                CampaignState state = LandFrontTests.NewState(folder);
                LandFronts land = LandFrontTests.LandOf(state);
                LandRail r = land.Rail;
                int me = land.SideIndex(side);
                foreach (var (node, starved) in r.AiTargets(side, 99))
                {
                    int enemy = land.Owner[r.NodeCell[r.IndexOf(node.id)]];
                    var line = land.ContactCells().Where(i => land.Owner[i] == enemy && land.Next[i].Any(x => land.Owner[x] == me) && land.SupplyAt(i, enemy) > 0).ToList();
                    r.Cut(node.id);
                    int now = line.Count(i => land.SupplyAt(i, enemy) == 0);
                    Repair(land, state, node.id);
                    Assert.True(now == starved, $"{folder} {side} {node.id}: its cut starves {now} line cells ({starved} told)");
                }
            }
        {
            CampaignState state = LandFrontTests.NewState("atlantic_1972_hold_the_gap");
            LandFronts land = LandFrontTests.LandOf(state);
            LandRail r = land.Rail;
            int blue = land.SideIndex("blue"), red = land.SideIndex("red");
            LandCell oslo = land.Map.Cells[r.NodeCell[r.IndexOf("oslo")]];
            Assert.True(land.Owner[oslo.Index] == blue && r.Railed(oslo.Index, blue), "Oslo blue's, its pocket on the rail");
            var pocket = land.ContactCells().Where(i => land.Owner[i] == blue && land.Comp[i] == land.Comp[oslo.Index] && land.Next[i].Any(x => land.Owner[x] == red)).ToList();
            Assert.True(pocket.Count >= LandRail.AiLeastStarved && pocket.All(i => land.SupplyAt(i, blue) > 0), $"the pocket's line fed ({pocket.Count} cells)");
            Assert.True(!r.AiTargets("red", 99).Any(t => t.Node.id == "oslo"), "Oslo no target for red");
            r.Cut("oslo");
            Assert.True(!r.Railed(oslo.Index, blue) && pocket.All(i => land.SupplyAt(i, blue) > 0), "cut, the pocket falls back to the H rule, none starved");
        }
    }

    // (Performance first) The rail's cost: a quiet hour (no cell changing hands, no cut) works each side's rail pieces out once at
    // most, no cell swept; after a cell changes hands the rail's own work (the pieces, the groups' relabel apart) well under a millisecond;
    // a line cell's supply a few candidates looked at.
    public static void TheRailSupplyStepIsCheap()
    {
        foreach (string folder in Playable)
        {
            CampaignState state = LandFrontTests.NewState(folder);
            LandFronts land = LandFrontTests.LandOf(state);
            LandRail r = land.Rail;
            List<int> line = land.ContactCells();
            r.Railed(line[0], land.Owner[line[0]]);
            int recounts = r.Recounts;
            var query = new Stopwatch();
            for (int h = 0; h < 24; h++)
            {
                state.Now = state.Now.AddHours(1);
                query.Start();
                foreach (int i in line)
                    land.SupplyAt(i, land.Owner[i]);
                query.Stop();
            }
            Assert.True(r.Recounts - recounts <= 24 * land.Sides.Length, $"{folder}: a quiet hour's pieces once a side at most ({r.Recounts - recounts})");
            var rail = new Stopwatch();
            int rounds = 40;
            for (int k = 0; k < rounds; k++)
            {
                int i = line[k % line.Count];
                string was = land.OwnerOf(land.Map.Cells[i]);
                foreach (string to in new[] { land.Sides.First(s => s != was), was })
                {
                    land.SetOwner(land.Map.Cells[i], to);
                    land.Relabel();
                    rail.Start();
                    r.Railed(i, land.Owner[i]);
                    rail.Stop();
                }
            }
            double ms = rail.Elapsed.TotalMilliseconds / (2 * rounds), hour = query.Elapsed.TotalMilliseconds / 24;
            Console.WriteLine($"    {folder}: the rail worked out again after a change of hands {ms:0.000} ms; the supply of its {line.Count} line cells {hour:0.000} ms an hour");
            Assert.True(ms < 0.5 && hour < 2, $"{folder}: {ms:0.000} ms, {hour:0.000} ms");
        }
    }

    // (Junctions and depots are strike targets for both sides' air) A flight with a strike loadout over an enemy rail target:
    // the strike resolved at once (a weight of 200 or more cuts the node for 24-48 h), its weapons for targets ashore spent, home, both sides
    // told; refused at our own node, at a node that is no target, without a strike loadout; too light a strike cuts nothing.
    public static void AFlightStrikesARailTarget()
    {
        var (sim, _) = LandOutcomeTests.Fresh("east_asia_1985", fixedCatalog: true);
        LandRail rail = sim.Fronts.Rail;
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && sim.State.Base(s.BaseId) != null && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 2);
        Flight Over(string nodeId, int bombs, string loadout = "StrikeHeavy")
        {
            RailNodeDefinition node = rail.Node(nodeId);
            var flight = new Flight
            {
                Id = sim.State.NextId(), Name = $"Raid {sim.State.Flights.Count + 1}", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = squadron.Airframes[0].UnitIni,
                LoadoutName = loadout, Position = GeoPoint.Offset(new GeoPoint(node.lat, node.lon), 90, 3), SpeedKnots = 450, FuelNm = 9000, MaxFuelNm = 9000,
            };
            foreach (Airframe a in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(2))
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.Weapons["bomb"] = bombs;
            sim.State.Flights.Add(flight);
            return flight;
        }
        Flight own = Over("daejeon", 12);
        Assert.True(sim.Missions.StrikeRail(own, "daejeon")?.Contains("not the enemy's") == true, "our own junction: refused");
        int plain = Enumerable.Range(0, rail.Nodes.Count).First(n => !rail.IsTarget(n));
        Assert.True(sim.Missions.StrikeRail(own, rail.Nodes[plain].id)?.Contains("no rail target") == true, "no target: refused");
        Flight fighters = Over("pyongyang", 12, loadout: "AirToAir");
        Assert.True(sim.Missions.StrikeRail(fighters, "pyongyang")?.Contains("strike loadout") == true, "no strike loadout: refused");
        Flight light = Over("pyongyang", 2);
        Assert.True(sim.Missions.StrikeRail(light, "pyongyang") == null && sim.State.Fronts.RailCuts.Count == 0 && light.Returning, "two bombs: too light, nothing cut");
        Flight raid = Over("pyongyang", 12);
        Assert.True(sim.Missions.StrikeRail(raid, "pyongyang") == null, "strike ordered");
        int n = rail.IndexOf("pyongyang");
        Assert.True(rail.IsCut(n) && rail.RepairedAt(n) is DateTime until && (until - sim.State.Now).TotalHours >= LandRail.CutMinHours, "Pyongyang cut for 24-48 h");
        Assert.True(raid.Returning && raid.Weapons["bomb"] == 0, "its bombs spent, home");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.StartsWith("Air strike on the rail at Pyongyang")), "the enemy told");
    }

    // ((Rail a temporary target, closed after a hit) Pyongyang cut by a raid is no target while cut and 72 h after
    // its repair, by either side: a flight's and a group's orders refused with the time it opens, the AI's choice skips it, the map's tooltip
    // says until when; a salvo already on its way when it closed does nothing and says so, no order told; open again at its time, forgotten.)
    public static void ACutNodeIsClosedUntil72HoursAfterItsRepair()
    {
        var (sim, _) = LandOutcomeTests.Fresh("east_asia_1985", fixedCatalog: true);
        LandRail rail = sim.Fronts.Rail;
        int n = rail.IndexOf("pyongyang");
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && sim.State.Base(s.BaseId) != null && s.Airframes.Count(a => a.Status == AirframeStatus.Ready) >= 4);
        Flight Over(int bombs)
        {
            var flight = new Flight
            {
                Id = sim.State.NextId(), Name = $"Raid {sim.State.Flights.Count + 1}", SideId = "blue", Nation = "US", SquadronId = squadron.Id, UnitIni = squadron.Airframes[0].UnitIni,
                LoadoutName = "StrikeHeavy", Position = GeoPoint.Offset(new GeoPoint(rail.Nodes[n].lat, rail.Nodes[n].lon), 90, 3), SpeedKnots = 450, FuelNm = 9000, MaxFuelNm = 9000,
            };
            foreach (Airframe a in squadron.Airframes.Where(a => a.Status == AirframeStatus.Ready).Take(2))
            {
                a.Status = AirframeStatus.Airborne;
                flight.Airframes.Add(a);
            }
            flight.Weapons["bomb"] = bombs;
            sim.State.Flights.Add(flight);
            return flight;
        }
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0);
        group.PortId = null;
        group.DestinationPortId = null;
        group.Route.Clear();
        group.Position = new GeoPoint(37.6, 124.0);
        foreach (Hull ship in group.Ships)
            ship.Ammo["tlam"] = 4;
        // A salvo on its way, then a raid cuts the node first.
        Assert.True(sim.Missions.StrikeRail(group, "pyongyang", 4) == null && rail.ClosedUntil(n) == null, "(fired while it is open)");
        int landed = 0;
        sim.Strikes.Landed += s => landed += s.RailNodeId == "pyongyang" ? 1 : 0;
        Assert.True(sim.Missions.StrikeRail(Over(12), "pyongyang") == null && rail.RepairedAt(n) != null && landed == 1, "Pyongyang cut by the raid");
        DateTime until = rail.RepairedAt(n).Value;
        DateTime opens = until.AddHours(LandRail.ClosedAfterRepairHours);
        Assert.True(rail.ClosedUntil(n) == opens && sim.State.Fronts.RailClosed["pyongyang"] == opens, "closed until 72 h after its repair");
        sim.Strikes.FlySalvos(5);
        Assert.True(sim.State.Salvos.Count == 0 && rail.RepairedAt(n) == until && landed == 1
                    && sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.Contains("on the rail at Pyongyang: the line there was cut lately and is no target until") && m.Text.EndsWith("nothing struck.")),
                    "the salvo on its way does nothing and says so, no order told");
        // Orders refused, with when it opens; the AI skips it.
        string refusedAir = sim.Missions.StrikeRail(Over(12), "pyongyang"), refusedSea = sim.Missions.StrikeRail(group, "pyongyang", 1);
        Assert.True(refusedAir?.StartsWith("The rail at Pyongyang is cut, repaired ") == true && refusedAir.Contains($"no strike target again until {TimeText.At(opens, sim.State.Now)}")
                    && refusedSea == refusedAir, $"refused: {refusedAir} / {refusedSea}");
        Assert.True(!rail.AiTargets("blue", 99).Any(t => t.Node.id == "pyongyang"), "the AI skips it");
        Assert.True(rail.Describe(n).Contains("No strike target again until"), rail.Describe(n));
        // Repaired: still closed, said so; 72 h on, open and forgotten.
        sim.State.Now = until.AddMinutes(1);
        rail.Prune();
        string after = sim.Missions.StrikeRail(Over(12), "pyongyang");
        Assert.True(!rail.IsCut(n) && after?.StartsWith("The rail at Pyongyang was cut lately: no strike target again until") == true, $"repaired, still closed: {after}");
        sim.State.Now = opens;
        rail.Prune();
        Assert.True(rail.ClosedUntil(n) == null && sim.State.Fronts.RailClosed.Count == 0 && sim.Missions.StrikeRail(Over(12), "pyongyang") == null && rail.IsCut(n),
                    "72 h after its repair: open, forgotten, cut again");
        // (A raid still on its way when another cuts the node: called off with its bombs aboard, not flown on to strike nothing.)
        sim.State.Now = rail.ClosedUntil(n).Value;
        rail.Prune();
        Flight late = Over(12);
        late.Position = GeoPoint.Offset(new GeoPoint(rail.Nodes[n].lat, rail.Nodes[n].lon), 90, 80);
        Assert.True(sim.Missions.StrikeRail(late, "pyongyang") == null && late.Mission?.Kind == MissionKind.StrikeRail && !rail.IsCut(n), "(a raid ordered from 80 nm off, on its way)");
        Assert.True(sim.Missions.StrikeRail(Over(12), "pyongyang") == null && rail.IsCut(n), "(cut by another first)");
        sim.Missions.Update();
        Assert.True(late.Mission == null && late.Returning && late.Weapons["bomb"] == 12
                    && sim.State.Messages.Any(m => m.SideId == "blue" && m.Text.StartsWith(late.Name + ": The rail at Pyongyang is cut") && m.Text.EndsWith("Strike over.")),
                    $"called off: mission {late.Mission?.Kind}, returning {late.Returning}, bombs {late.Weapons["bomb"]}");
    }

    // (Ship and submarine land-attack missiles can strike rail junctions and depots too, as they can bases) A group at sea
    // with Tomahawks in reach of Pyongyang: refused at our own junction and out of reach; its salvo fired out of the magazines, flying on the
    // map at the node (SalvoView), and over it the node cut 24-48 h, the enemy told.
    public static void ShipMissilesStrikeARailTarget()
    {
        var (sim, _) = LandOutcomeTests.Fresh("east_asia_1985", fixedCatalog: true);
        LandRail rail = sim.Fronts.Rail;
        TaskForce group = sim.State.TaskForces.First(t => t.SideId == "blue" && t.Convoy == null && t.Ships.Count > 0);
        group.PortId = null;
        group.DestinationPortId = null;
        group.Route.Clear();
        group.Position = new GeoPoint(37.6, 124.0);
        foreach (Hull ship in group.Ships)
            ship.Ammo["tlam"] = 4;
        Assert.True(sim.Missions.StrikeRail(group, "daejeon", 2)?.Contains("not the enemy's") == true, "our own junction: refused");
        group.Position = new GeoPoint(10.0, 160.0);
        Assert.True(sim.Missions.StrikeRail(group, "pyongyang", 2)?.Contains("reach") == true, "out of reach: refused");
        group.Position = new GeoPoint(37.6, 124.0);
        int aboard = group.Ships.Sum(s => s.Ammo["tlam"]);
        Assert.True(sim.Missions.StrikeRail(group, "pyongyang", 4) == null, "fired");
        Salvo salvo = sim.State.Salvos.Single(s => s.RailNodeId == "pyongyang");
        Assert.True(salvo.BaseId == null && group.Ships.Sum(s => s.Ammo["tlam"]) == aboard - 4 && salvo.Count == 4, "four out of its magazines, a salvo at the node");
        Assert.True(SalvoView.Of(sim.State, new FixedCatalog(), salvo)?.Label.Contains("the rail at Pyongyang") == true, "on the map, at the rail");
        sim.Strikes.FlySalvos(5);
        int n = rail.IndexOf("pyongyang");
        Assert.True(sim.State.Salvos.Count == 0 && rail.IsCut(n), "over it: Pyongyang cut");
        Assert.True(sim.State.Messages.Any(m => m.SideId == "red" && m.Text.Contains("on the rail at Pyongyang")), "the enemy told");
    }
}
