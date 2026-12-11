using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework F3: no gaps between sectors, every sector in a fleet; borders baked like the land cells;
// everything under direct control by default; a TF starts in its home port's sector; new ships join the delivery port's sector (Reinforce
// tick); only task forces are reassignable) The baked sectors of the three playable campaigns (tools/SectorBake -> sectors.bin;
// Sim/SectorMap): up to date, every pixel in a sector, every sector in a fleet, places where they belong, the fill by water and the same every
// time; and the command tree's fleets and sectors: made for a new game and an older save, bases by place, task forces by home port, the
// Reinforce tick, reassignment, who handles "needs orders", saves.
internal static class SectorTests
{
    private static readonly string[] Playable = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" };

    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Definition(string folder) =>
        Definitions.TryGetValue(folder, out CampaignDefinition d) ? d : Definitions[folder] = CampaignDefinition.Load(TestPaths.Campaign(folder));

    private static string RepoFile(params string[] parts) =>
        Path.Combine(new[] { Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(TestPaths.Campaign(Playable[0]))))) }.Concat(parts).ToArray());

    // Each campaign's sectors.bin loads, baked from campaign.json as it is now (its sectors, bounds, straits), the game's heightmap and this
    // SectorMap.cs; Red Storm Rising and the tests' fixture have none.
    public static void TheBakedSectorsAreUpToDate()
    {
        string heightmap = LandMap.FnvFile(TestPaths.Heightmap), tool = SectorMap.ToolHashOf(RepoFile("src", "Core", "Sim", "SectorMap.cs"));
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = Definition(folder);
            SectorMap map = SectorMap.For(definition);
            Assert.True(map != null, $"{folder}: sectors.bin");
            string stale = map.CampaignHash != SectorMap.InputsHash(definition) ? "campaign.json's sectors, bounds or straits"
                : map.HeightmapHash != heightmap ? "the game's heightmap (a game update?)"
                : map.ToolHash != tool ? "src/Core/Sim/SectorMap.cs" : null;
            Assert.True(stale == null, $"{folder}: sectors.bin is older than {stale}: run tools/SectorBake");
            Assert.True(map.SectorIds.SequenceEqual(definition.sectors.Select(s => s.id)), $"{folder}: the sectors in campaign.json's order");
            Assert.True(map.LoadMs < 500, $"{folder}: loaded in {map.LoadMs} ms");
        }
        Assert.True(SectorMap.For(CampaignDefinition.Load(TestPaths.Fixture)) == null, "the tests' fixture: none");
    }

    // (No gaps between sectors, every sector in a fleet) Every pixel of the bounds, sea and land, in exactly one sector; every sector
    // with sea of its own and a known fleet; every fleet with sectors and a fleet base of the player's side; every base of the campaign in a
    // sector.
    public static void EveryPixelHasASectorAndEverySectorAFleet()
    {
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = Definition(folder);
            SectorMap map = SectorMap.For(definition);
            int n = map.SectorIds.Length;
            Assert.True(map.Raster.Length == map.Cols * map.Rows && map.Raster.All(v => SectorMap.SectorOf(v) >= 0 && SectorMap.SectorOf(v) < n),
                $"{folder}: every pixel in a sector");
            Assert.True(map.SeaPixels.All(p => p > 0), $"{folder}: every sector with sea of its own");
            // ((Rework F3b: the chain on both sides) Each side's: every sector in exactly one of its fleets, its fleets each with
            // sectors and a fleet base and depot of its own; the command tree's side the player's.)
            string player = definition.sides.First(s => s.Playable).id;
            Assert.True(definition.CommandSideId == player && definition.sectors.All(s => s.fleet == s.FleetOf(player)), $"{folder}: the tree's fleets the player's");
            foreach (SideDefinition side in definition.sides)
            {
                List<FleetDefinition> fleets = definition.FleetsOf(side.id).ToList();
                Assert.True(fleets.Count > 0, $"{folder}: {side.id} has fleets");
                Assert.True(definition.sectors.All(s => fleets.Count(f => f.regions.Contains(s.id)) == 1 && fleets.Any(f => f.id == s.FleetOf(side.id))), $"{folder}: every sector in one fleet of {side.id}");
                Assert.True(fleets.All(f => definition.sectors.Any(s => s.FleetOf(side.id) == f.id)), $"{folder}: every fleet of {side.id} with sectors");
                Assert.True(fleets.All(f => definition.bases.FirstOrDefault(b => b.id == f.@base)?.side == side.id), $"{folder}: each fleet base of {side.id} its own");
                Assert.True(fleets.All(f => definition.bases.FirstOrDefault(b => b.id == f.depot) is BaseDefinition d && d.depot && d.side == side.id), $"{folder}: each fleet of {side.id} with a depot of its own");
            }
            Assert.True(definition.bases.All(b => map.SectorAt(b.lat, b.lon) != null), $"{folder}: every base in a sector");
            // (The bounds' corners and a place far off them: a sector each, the nearest edge pixel's.)
            GeoBounds bounds = definition.bounds;
            foreach (var (lat, lon) in new[] { (bounds.latMin, bounds.lonMin), (bounds.latMax, bounds.lonMax), (-89.0, bounds.lonMin - 40), (89.0, bounds.lonMax + 40) })
                Assert.True(map.SectorAt(lat, lon) != null, $"{folder}: a sector at {lat}, {lon}");
        }
    }

    // Places in the baked sectors: the fleet bases in their own fleet's sectors, the Pacific's longitudes past 180 found either way.
    public static void PlacesFallInTheirSectors()
    {
        void At(string folder, double lat, double lon, string want)
        {
            string got = SectorMap.For(Definition(folder)).SectorAt(lat, lon);
            Assert.True(got == want, $"{folder}: {lat}, {lon} in {got}, expected {want}");
        }
        string blue = "east_asia_1985", red = "pacific_1985_red_tide", gap = "atlantic_1972_hold_the_gap";
        foreach (var (folder, lat, lon, want) in new[]
                 {
                     (blue, 35.3, 139.7, "japan_pacific"), (blue, 35.5, 135.4, "sea_of_japan"), (blue, 33.2, 129.7, "sea_of_japan"), (blue, 13.4, 144.6, "philippine_sea"),
                     (blue, 21.4, 202.0, "central_pacific"), (blue, 21.4, -158.0, "central_pacific"), (blue, -12.5, 130.8, "timor_arafura"), (blue, -33.9, 151.2, "coral_tasman"),
                     (blue, 8.7, 167.7, "central_pacific"), (blue, 52.9, 158.5, "north_pacific"), (blue, 19.3, 166.6, "central_pacific"), (blue, 28.2, 182.6, "central_pacific"),
                     (blue, 14.8, 120.3, "south_china_sea"), (blue, 1.3, 103.8, "malacca_strait"), (blue, 26.3, 127.9, "east_china_sea"), (blue, 41.2, 141.2, "japan_pacific"),
                     (red, 43.1, 131.9, "sea_of_japan"), (red, 11.9, 109.2, "south_china_sea"), (red, 36.1, 120.3, "yellow_sea"), (red, 31.4, 121.5, "east_china_sea"),
                     (red, 21.2, 110.4, "northern_south_china_sea"), (red, 26.0, 119.4, "taiwan_strait"), (red, 49.0, 140.3, "sea_of_japan"), (red, 46.6, 142.8, "sea_of_okhotsk"),
                     (gap, 37.0, -76.3, "western_atlantic"), (gap, 54.3, 10.2, "baltic_sea"), (gap, 50.8, -1.1, "channel_approaches"), (gap, 40.8, 14.3, "western_med"),
                     (gap, 44.6, 33.5, "black_sea"), (gap, 64.0, -22.6, "giuk_gap"), (gap, 53.0, 4.8, "north_sea"), (gap, 69.1, 33.4, "norwegian_barents"),
                     (gap, 38.7, -9.2, "eastern_atlantic"), (gap, 35.5, 24.1, "eastern_med"), (gap, 40.5, 17.2, "western_med"), (gap, 36.1, -5.4, "western_med"),
                     (gap, 56.1, -4.8, "giuk_gap"), (gap, 41.0, 29.0, "eastern_med"), (gap, 64.6, 39.8, "norwegian_barents"),
                 })
            At(folder, lat, lon, want);
        foreach (string folder in Playable)
        {
            CampaignDefinition definition = Definition(folder);
            SectorMap map = SectorMap.For(definition);
            // ((Rework F3b) Both sides' fleets.)
            foreach (FleetDefinition fleet in definition.fleets)
            {
                BaseDefinition home = definition.bases.First(b => b.id == fleet.@base);
                string sector = map.SectorAt(home.lat, home.lon);
                Assert.True(definition.sectors.First(s => s.id == sector).FleetOf(definition.FleetSideOf(fleet)) == fleet.id, $"{folder}: {fleet.name}'s base {home.id} in its own fleet's sector ({sector})");
            }
        }
    }

    // (The same regions for both sides) Both Pacific campaigns read one regions file and bake one map: the same regions in
    // the same order, the same raster, each region in exactly one of each side's fleets (blue's in Pacific 1985, red's in Red Tide); the
    // Pacific's 17 and the Atlantic's 12; no region a sliver nor bigger than an ocean (its sea 3,000 to 30,000,000 square nm: the
    // Taiwan Strait the smallest, the open oceans the largest).
    public static void BothSidesShareTheTheatresRegions()
    {
        CampaignDefinition blue = Definition("east_asia_1985"), red = Definition("pacific_1985_red_tide"), gap = Definition("atlantic_1972_hold_the_gap");
        Assert.True(blue.SeaRegionsPath != null && blue.SeaRegionsPath == red.SeaRegionsPath, "one regions file for both Pacific campaigns");
        Assert.True(blue.sectors.Select(s => s.id).SequenceEqual(red.sectors.Select(s => s.id)), "the same regions, in the same order");
        SectorMap a = SectorMap.For(blue), b = SectorMap.For(red);
        Assert.True(a.Raster.SequenceEqual(b.Raster) && a.CampaignHash == b.CampaignHash, "the same baked map");
        Assert.True(blue.sectors.Any(s => s.fleet == "3rd_fleet" && s.id == "sea_of_okhotsk") && red.sectors.First(s => s.id == "sea_of_okhotsk").fleet == "pacific_fleet",
            "each side gives the regions to its own fleets");
        Assert.InRange(blue.sectors.Count, 12, 22, "the Pacific's regions");
        Assert.InRange(gap.sectors.Count, 8, 22, "the Atlantic's regions");
        foreach (CampaignDefinition d in new[] { blue, gap })
        {
            SectorMap map = SectorMap.For(d);
            for (int i = 0; i < map.SectorIds.Length; i++)
            {
                // (A sea pixel's area: 6 x 6 nm by the cosine of its latitude; the label's latitude stands for the region's.)
                double nm2 = map.SeaPixels[i] * 36 * Math.Cos(map.Labels[i].Lat * Math.PI / 180);
                Assert.InRange(nm2, 3000, 30000000, $"{map.SectorIds[i]}'s sea, square nm");
            }
        }
    }

    // The fill on a made-up sea: two seas joined round the end of a long peninsula, an area over each; a bay on the west sea's shore right by
    // the east sea's area (across the peninsula) is the west's (by water, not as the crow flies); the land on each side its own sea's; a sector
    // whose areas hold no sea refused; baked twice, the same raster.
    public static void TheFillGoesByWaterAndIsTheSameEveryTime()
    {
        var bounds = new GeoBounds { latMin = 0, latMax = 10, lonMin = 100, lonMax = 110 };
        // (Sea everywhere but a peninsula along lon 105 from the north edge down to lat 2, and a block of land at lon 100-101.)
        Heightmap heights = Heightmap.Made(bounds, (lat, lon) => (short)(lon > 104.8 && lon < 105.2 && lat > 2 || lon < 101 ? 10 : -100));
        CampaignDefinition Made(params (string Id, double[][] Area)[] sectors)
        {
            var d = new CampaignDefinition { name = "made", bounds = bounds };
            d.fleets.Add(new FleetDefinition { id = "f", name = "F" });
            foreach (var (id, area) in sectors)
                d.sectors.Add(new SectorDefinition { id = id, name = id, fleet = "f", areas = new List<List<double[]>> { area.ToList() } });
            return d;
        }
        CampaignDefinition two = Made(("west", new[] { new[] { 9.0, 101.5 }, new[] { 9.0, 103.0 }, new[] { 7.0, 103.0 }, new[] { 7.0, 101.5 } }),
            ("east", new[] { new[] { 9.0, 105.5 }, new[] { 9.0, 109.0 }, new[] { 4.0, 109.0 }, new[] { 4.0, 105.5 } }));
        SectorMap a = SectorMap.Bake(two, heights), b = SectorMap.Bake(two, heights);
        Assert.True(a.Raster.SequenceEqual(b.Raster) && a.Labels.SequenceEqual(b.Labels), "baked twice: the same");
        Assert.True(a.Raster.All(v => SectorMap.SectorOf(v) is 0 or 1), "every pixel in one of the two");
        Assert.True(a.SectorAt(8.0, 104.6) == "west", $"the west sea's water by the peninsula: {a.SectorAt(8.0, 104.6)}");
        Assert.True(a.SectorAt(8.0, 105.4) == "east", "the east sea's");
        Assert.True(a.SectorAt(5.0, 100.5) == "west", "the land on the west: its nearest sea's");
        Assert.True(SectorMap.IsSea(a.Raster[a.Cols * (a.Rows / 2) + a.Cols / 4]) && !SectorMap.IsSea(a.Raster[a.Cols * (a.Rows / 2) + 5])
                    && !SectorMap.IsSea(a.Raster[a.Cols * (a.Rows / 2) + a.Cols / 2]), "sea and land marked");
        // (Round the peninsula's end the two meet: a border line there, none along the peninsula's land.)
        LandBorders.Lines lines = SectorMap.BordersOf(a);
        Assert.True(lines.All.Count >= 1 && lines.All.All(l => l.Lat.Min() < 3.5), $"the border only round the peninsula's end ({lines.All.Count} lines)");
        bool refused = false;
        try
        {
            SectorMap.Bake(Made(("west", new[] { new[] { 9.0, 100.1 }, new[] { 9.0, 100.9 }, new[] { 1.0, 100.9 } })), heights);
        }
        catch (InvalidDataException)
        {
            refused = true;
        }
        Assert.True(refused, "a sector over land only refused");
        // (Written and read back: the same.)
        string folder = Path.Combine(Path.GetTempPath(), "dcm-sector-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            a.Write(folder);
            SectorMap loaded = SectorMap.Load(folder);
            Assert.True(loaded.Raster.SequenceEqual(a.Raster) && loaded.SectorIds.SequenceEqual(a.SectorIds) && loaded.Cols == a.Cols && loaded.Rows == a.Rows
                        && loaded.SectorAt(8.0, 104.6) == "west", "read back the same");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    // ---- The command tree ----

    // The tests' world with Pacific 1985's fleets and sectors and its baked map, the tree built from them as for a new game.
    private static CampaignSim World()
    {
        CampaignDefinition pacific = Definition("east_asia_1985");
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = pacific.fleets;
            c.sectors = pacific.sectors;
        });
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(pacific);
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static string SectorOf(CampaignSim sim, int moverId) => sim.State.Command.SectorOf(sim.State.Command.NodeOf(moverId))?.SectorId;

    // A new game: Theatre > the four fleets > their sectors; every base under the sector of its place, every task force under its home port's;
    // everything still under the player's direct control (nothing Automatic, "needs orders" his).
    public static void TheTreeGetsFleetsAndSectors()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Assert.True(tree.SectorsBuilt, "built");
        Assert.True(tree.Fleets.Select(f => f.FleetId).SequenceEqual(new[] { "7th_fleet_north", "7th_fleet_south", "australian_fleet", "3rd_fleet" }), "the fleets");
        Assert.True(tree.Fleets.All(f => f.ParentId == tree.Root.Id && f.Setting == Automation.Inherit), "under the Theatre, no setting of their own");
        Assert.True(tree.SectorsOf(tree.FleetNode("7th_fleet_north")).Select(s => s.SectorId).SequenceEqual(new[] { "sea_of_japan", "japan_pacific", "taiwan_strait", "yellow_sea", "east_china_sea" }),
            "7th Fleet North's sectors");
        Assert.True(tree.Nodes.Count(n => n.Level == CommandLevel.Sector) == 17, "17 sea regions");
        Assert.True(tree.SectorOf(tree.NodeOfBase("maizuru"))?.SectorId == "sea_of_japan" && tree.SectorOf(tree.NodeOfBase("yokosuka"))?.SectorId == "japan_pacific"
                    && tree.SectorOf(tree.NodeOfBase("guam"))?.SectorId == "philippine_sea", "bases by place");
        Assert.True(tree.Nodes.Where(n => n.Level == CommandLevel.Base).All(n => tree.SectorOf(n) != null), "every base in a sector");
        Assert.True(SectorOf(sim, Group(sim, "DESRON 15").Id) == "japan_pacific" && SectorOf(sim, Group(sim, "Escort Flotilla 3").Id) == "sea_of_japan"
                    && SectorOf(sim, Group(sim, "Escort Flotilla 2").Id) == "sea_of_japan" && SectorOf(sim, Group(sim, "SUBRON 15").Id) == "philippine_sea",
            "task forces by home port");
        Assert.True(tree.Nodes.Where(n => n.Level is CommandLevel.TaskForce or CommandLevel.Base).All(n => !tree.Automatic(n) && tree.PlayerIsSuperior(n)),
            "all under direct control, the player their handler");
        Assert.True(tree.FleetOf(tree.NodeOf(Group(sim, "DESRON 15").Id))?.FleetId == "7th_fleet_north", "its fleet");
        // (Synced again: nothing moves.)
        string before = string.Join(",", tree.Nodes.Select(n => $"{n.Id}:{n.ParentId}"));
        tree.Sync(sim.State);
        Assert.True(string.Join(",", tree.Nodes.Select(n => $"{n.Id}:{n.ParentId}")) == before, "the same at the next step");
    }

    // An older save (a tree of F1/F2, no sectors): the levels put in, every task force to its home sector (at sea: its place's), its own
    // setting, steering and work kept; still the player's to handle unless its sector runs on its own.
    public static void AnOlderSaveGetsTheLevelsInserted()
    {
        CampaignDefinition pacific = Definition("east_asia_1985");
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = pacific.fleets;
            c.sectors = pacific.sectors;
        });
        CommandTree tree = sim.State.Command;
        Assert.True(!tree.SectorsBuilt && tree.Nodes.All(n => n.Level is CommandLevel.Theatre or CommandLevel.TaskForce or CommandLevel.Base), "an F2 tree without the map");
        TaskForce desron = Group(sim, "DESRON 15");
        sim.Orders.Sortie(desron);
        desron.Position = new GeoPoint(39.5, 134.5);
        desron.Route.Clear();
        Assert.True(sim.Missions.Patrol(desron, desron.Position) == null, "patrol ordered");
        CommandNode node = tree.NodeOf(desron.Id);
        tree.Set(node, Automation.Automatic);
        node.Steering.Stance = Stance.Attack;
        tree.Sync(sim.State);
        sim.State.Sectors = SectorMap.For(pacific);
        tree.Sync(sim.State);
        Assert.True(tree.SectorsBuilt && tree.Fleets.Count() == 4, "the levels inserted");
        Assert.True(tree.NodeOf(desron.Id) == node && SectorOf(sim, desron.Id) == "sea_of_japan", "at sea: its place's sector");
        Assert.True(tree.Automatic(node) && node.Steering.Stance == Stance.Attack && node.Work?.Kind == MissionKind.Patrol, "its setting, steering and work kept");
        Assert.True(tree.HandlerOf(node) == null, "its sector under direct control: the player handles it");
        tree.Set(tree.SectorNode("sea_of_japan"), Automation.Automatic);
        Assert.True(tree.HandlerOf(node) == tree.SectorNode("sea_of_japan") && !tree.PlayerIsSuperior(node), "an Automatic sector handles it");
        tree.Set(tree.SectorNode("sea_of_japan"), Automation.Inherit);
        tree.Set(tree.FleetNode("7th_fleet_north"), Automation.Automatic);
        Assert.True(tree.HandlerOf(node) == tree.SectorNode("sea_of_japan"), "a sector run by its Automatic fleet's setting: the sector's commander handles it");
    }

    // (New ships join the delivery port's sector (Reinforce tick)) A ship delivered at Maizuru joins the Sea of Japan; with that
    // sector's Reinforce off, the next one is the Theatre's (his own). A group split off keeps its parent's sector (CommandTree.Inherit).
    public static void NewShipsJoinByTheReinforceTick()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce Deliver(string name, string portId)
        {
            BaseDefinition port = sim.State.Base(portId);
            var group = new TaskForce { Id = sim.State.NextId(), Name = name, SideId = "blue", PortId = portId, Position = sim.State.Position(port), InPortSince = sim.State.Now };
            sim.State.TaskForces.Add(group);
            tree.Sync(sim.State);
            return group;
        }
        TaskForce first = Deliver("USS First", "maizuru");
        Assert.True(SectorOf(sim, first.Id) == "sea_of_japan", "joins the delivery port's sector");
        tree.SectorNode("sea_of_japan").Reinforce = false;
        TaskForce second = Deliver("USS Second", "maizuru");
        Assert.True(tree.NodeOf(second.Id).ParentId == tree.Root.Id, "Reinforce off: the Theatre's");
        Assert.True(SectorOf(sim, first.Id) == "sea_of_japan", "the first stays");
        TaskForce third = Deliver("USS Third", "guam");
        Assert.True(SectorOf(sim, third.Id) == "philippine_sea", "another sector's tick on");
        var split = new TaskForce { Id = sim.State.NextId(), Name = "Split", SideId = "blue", PortId = "maizuru", Position = first.Position };
        sim.State.TaskForces.Add(split);
        tree.Inherit(sim.State, third.Id, split.Id);
        tree.Sync(sim.State);
        Assert.True(SectorOf(sim, split.Id) == "philippine_sea", "a split keeps its parent's sector");
    }

    // (Only task forces are reassignable; bases stay) A task force assigned to another sector (any fleet's) or to the Theatre,
    // told; a base refused and kept in its sector, even synced again.
    public static void OnlyTaskForcesAreReassigned()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        int told = sim.State.Messages.Count;
        Assert.True(tree.AssignToSector(sim.State, desron.Id, "philippine_sea") == null && SectorOf(sim, desron.Id) == "philippine_sea", "assigned");
        Assert.True(sim.State.Messages.Count > told && sim.State.Messages.Last().Text.Contains("Philippine Sea"), "told");
        tree.Sync(sim.State);
        Assert.True(SectorOf(sim, desron.Id) == "philippine_sea", "it stays where it was put");
        Assert.True(tree.AssignToSector(sim.State, desron.Id, null) == null && tree.NodeOf(desron.Id).ParentId == tree.Root.Id, "to the Theatre");
        Assert.True(tree.AssignToSector(sim.State, desron.Id, "nowhere") != null, "an unknown sector refused");
        Assert.True(tree.AssignToSector(sim.State, 0, "philippine_sea") != null, "a base (no task force) refused");
        tree.Move(tree.NodeOfBase("maizuru"), tree.SectorNode("coral_tasman"));
        tree.Sync(sim.State);
        Assert.True(tree.SectorOf(tree.NodeOfBase("maizuru"))?.SectorId == "sea_of_japan", "a base back in its own sector");
    }

    // (Rework F3-2b) The Admiralty Command tab's lines (CommandTree.Lines): fleet > its sectors > each sector's task forces then
    // bases, then "Under the theatre"; a folded fleet or sector hides what is under it; a task force assigned elsewhere moves there, at that
    // depth (its indent); a stance chosen there is the player's (locked) and passed down at once.
    public static void TheCommandTabListsByFleetAndSector()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        var folded = new HashSet<int>();
        List<(CommandNode Node, int Depth)> lines = tree.Lines(sim.State, folded);
        int At(CommandNode n) => lines.FindIndex(l => l.Node == n);
        CommandNode north = tree.FleetNode("7th_fleet_north"), sea = tree.SectorNode("sea_of_japan"), japan = tree.SectorNode("japan_pacific");
        Assert.True(lines[0].Node == north && lines[0].Depth == 0 && lines.Where(l => l.Node.Level == CommandLevel.Fleet).Select(l => l.Node).SequenceEqual(tree.Fleets.OrderBy(f => f.Id)),
            "the fleets first, in order");
        Assert.True(At(sea) > 0 && lines[At(sea)].Depth == 1 && At(japan) > At(sea), "sectors under their fleet");
        List<(CommandNode Node, int Depth)> underSea = lines.Skip(At(sea) + 1).TakeWhile(l => l.Depth == 2).ToList();
        Assert.True(underSea.Count > 0 && underSea.Select(l => l.Node).SequenceEqual(tree.Children(sea).Where(n => n.Level is CommandLevel.TaskForce or CommandLevel.Base && !n.Lost)
                        .OrderBy(n => n.Level == CommandLevel.Base ? 1 : 0).ThenBy(n => n.Commander, StringComparer.OrdinalIgnoreCase)),
            "its task forces by name, then its bases");
        Assert.True(underSea.SkipWhile(l => l.Node.Level == CommandLevel.TaskForce).All(l => l.Node.Level == CommandLevel.Base), "task forces before bases");
        Assert.True(lines.All(l => l.Node.Level != CommandLevel.Theatre), "nothing under the theatre: no such group");

        TaskForce desron = Group(sim, "DESRON 15");
        tree.AssignToSector(sim.State, desron.Id, null);
        lines = tree.Lines(sim.State, folded);
        var theatre = lines.FindIndex(l => l.Node.Level == CommandLevel.Theatre);
        Assert.True(theatre > 0 && theatre == lines.FindIndex(l => l.Node == tree.Root) && lines.Skip(theatre + 1).Any(l => l.Node.MoverId == desron.Id && l.Depth == 1)
                    && lines.Take(theatre).All(l => l.Node.MoverId != desron.Id), "assigned to the theatre: its line last, one level in");
        tree.AssignToSector(sim.State, desron.Id, "sea_of_japan");
        lines = tree.Lines(sim.State, folded);
        Assert.True(lines.Single(l => l.Node.MoverId == desron.Id).Depth == 2 && At(tree.NodeOf(desron.Id)) > At(sea) && At(tree.NodeOf(desron.Id)) < At(japan),
            "to the Sea of Japan: under it, two levels in");

        folded.Add(sea.Id);
        lines = tree.Lines(sim.State, folded);
        Assert.True(At(sea) >= 0 && lines[At(sea) + 1].Node == japan, "a folded sector: its own line only");
        folded.Add(north.Id);
        lines = tree.Lines(sim.State, folded);
        Assert.True(At(north) >= 0 && At(sea) < 0 && lines[At(north) + 1].Node.Level == CommandLevel.Fleet, "a folded fleet: its own line only");

        // (A stance chosen on the sector's line: his, locked, passed down at once.)
        CommandNode node = tree.NodeOf(desron.Id);
        tree.PlayerSets(sea, CommandRules.StanceKey, s => s.Stance = Stance.Attack);
        Assert.True(sea.Locked.Contains(CommandRules.StanceKey) && node.Steering.Stance == Stance.Attack && node.Given.Contains(CommandRules.StanceKey),
            "locked on the sector, its task force's at once");
    }

    // Saved and loaded: the fleets, sectors, where each task force is and the Reinforce ticks as they were; saved again, the same. An older
    // save (no tree) loaded with the sectors gets them.
    public static void SectorsSaveAndLoad()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        tree.AssignToSector(sim.State, desron.Id, "south_china_sea");
        tree.SectorNode("coral_tasman").Reinforce = false;
        tree.Set(tree.SectorNode("sea_of_japan"), Automation.Automatic);
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "F3", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        CommandTree back = loaded.Command;
        Assert.True(back.SectorsBuilt && back.Fleets.Count() == 4 && back.Nodes.Count(n => n.Level == CommandLevel.Sector) == 17, "the levels");
        Assert.True(back.SectorOf(back.NodeOf(desron.Id))?.SectorId == "south_china_sea", "where it was put");
        Assert.True(!back.SectorNode("coral_tasman").Reinforce && back.SectorNode("sea_of_japan").Reinforce, "the Reinforce ticks");
        Assert.True(back.SectorNode("sea_of_japan").Setting == Automation.Automatic, "a sector's setting");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");
        loaded.Sectors = sim.State.Sectors;
        back.Sync(loaded);
        Assert.True(back.SectorOf(back.NodeOf(desron.Id))?.SectorId == "south_china_sea", "synced after loading: still there");

        JObject root = JObject.Parse(saved);
        ((JObject)root["State"]).Remove("Command");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out refused);
        Assert.True(old != null, refused);
        old.Sectors = sim.State.Sectors;
        old.Command.Sync(old);
        Assert.True(old.Command.SectorsBuilt && old.Command.SectorOf(old.Command.NodeOf(desron.Id))?.SectorId == "japan_pacific"
                    && old.Command.Nodes.Where(n => n.Level is CommandLevel.TaskForce or CommandLevel.Base).All(n => !old.Command.Automatic(n)),
            "an older save: the levels, its home sector, everything Manual");
    }
}
