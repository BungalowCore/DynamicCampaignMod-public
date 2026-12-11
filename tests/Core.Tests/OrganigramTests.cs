using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;

// (Rework F5) The Admiralty Command tab's organigram (Core/Sim/Organigram: the theatre's box on top,
// the fleets' in a row, each fleet's sectors under it, each box's task forces and bases as lines; folding; what is under the mouse; a task
// force's line dropped on another sector assigns it, nothing else moves) and the four presets (Core/State/CommandPresets: a ladder from All
// direct control to Release everything; a group held by a direct order stays the player's).
internal static class OrganigramTests
{
    private static CampaignSim World()
    {
        CampaignDefinition pacific = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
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

    private static (double X, double Y) Middle(Organigram.Box box) => (box.X + box.Width / 2, box.Y + Organigram.HeaderHeight / 2);

    // The theatre's card on top, centred over the fleets; the fleets in a row in the tree's order; each fleet's sectors stacked under it in its
    // column; no two cards overlap; each card's lines its task forces in the list's order, its bases a count, its height to match; what is
    // under a point: the line there, a card's header no line. (The whole in a 1300 wide view at 100 %, the columns at most 307.)
    public static void TheOrganigramLaysOutTheTree()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        Organigram.Layout layout = Organigram.Build(sim.State, tree, 1300);
        Organigram.Box theatre = layout.Boxes[0];
        List<Organigram.Box> fleets = layout.Boxes.Where(b => b.Level == CommandLevel.Fleet).ToList();
        Assert.True(theatre.NodeId == tree.Root.Id && fleets.All(f => f.Y > theatre.Y + theatre.Height), "the theatre on top");
        Assert.True(fleets.Select(f => f.NodeId).SequenceEqual(tree.Fleets.OrderBy(f => f.Id).Select(f => f.Id)) && fleets.All(f => f.Y == fleets[0].Y)
                    && fleets.Zip(fleets.Skip(1), (a, b) => b.X > a.X + a.Width).All(x => x), "the fleets in a row, in order");
        double centre = (fleets.First().X + fleets.Last().X + fleets.Last().Width) / 2;
        Assert.True(Math.Abs(theatre.X + theatre.Width / 2 - centre) < 1, "the theatre centred over them");
        foreach (Organigram.Box fleet in fleets)
        {
            List<Organigram.Box> sectors = tree.SectorsOf(tree.Node(fleet.NodeId)).OrderBy(s => s.Id).Select(s => layout.BoxOf(s.Id)).ToList();
            Assert.True(sectors.Count > 0 && sectors.All(s => s != null && s.X > fleet.X && s.X + s.Width <= fleet.X + fleet.Width + 0.01), $"{tree.Node(fleet.NodeId).Commander}: its sectors in its column");
            Assert.True(sectors[0].Y > fleet.Y + fleet.Height && sectors.Zip(sectors.Skip(1), (a, b) => b.Y >= a.Y + a.Height).All(x => x), "stacked under it");
        }
        for (int i = 0; i < layout.Boxes.Count; i++)
            for (int j = i + 1; j < layout.Boxes.Count; j++)
            {
                Organigram.Box a = layout.Boxes[i], b = layout.Boxes[j];
                Assert.True(a.X + a.Width <= b.X || b.X + b.Width <= a.X || a.Y + a.Height <= b.Y || b.Y + b.Height <= a.Y, "no two boxes overlap");
            }
        Assert.True(layout.Boxes.All(b => b.X + b.Width <= layout.Width && b.Y + b.Height <= layout.Height) && layout.Width == 1300, "the whole inside the view");
        Assert.True(layout.Column == Organigram.MaxColumn && fleets.All(f => f.Width == layout.Column), "the columns as wide as allowed");
        Assert.True(layout.Links.Count == 2 + fleets.Count + fleets.Sum(f => tree.SectorsOf(tree.Node(f.NodeId)).Count() + 1), "the links: the bus, each fleet's drop, each sector's tick and spine");

        CommandNode sea = tree.SectorNode("sea_of_japan");
        Organigram.Box box = layout.BoxOf(sea.Id);
        var groups = new HashSet<int>(sim.State.TaskForces.Select(t => t.Id));
        List<CommandNode> under = CommandTree.UnitsUnder(tree.Nodes.ToLookup(n => n.ParentId), groups, sea).ToList();
        List<int> units = under.Where(n => n.Level == CommandLevel.TaskForce).Select(n => n.Id).ToList();
        List<int> listed = tree.Lines(sim.State, new HashSet<int>()).SkipWhile(l => l.Node != sea).Skip(1).TakeWhile(l => l.Depth == 2)
            .Where(l => l.Node.Level == CommandLevel.TaskForce).Select(l => l.Node.Id).ToList();
        Assert.True(units.Count > 0 && box.Units.SequenceEqual(units) && units.SequenceEqual(listed), "its lines its task forces, in the list's order");
        Assert.True(box.Bases == under.Count(n => n.Level == CommandLevel.Base) && box.Bases > 0, "its bases a count");
        Assert.True(Math.Abs(box.Height - (Organigram.HeaderHeight + units.Count * Organigram.LineHeight + Organigram.BottomPad)) < 0.01, "its height to match");
        for (int i = 0; i < units.Count; i++)
            Assert.True(layout.LineAt(box.X + 20, box.LineTop(i) + Organigram.LineHeight / 2) == units[i], "a line under the mouse");
        var (hx, hy) = Middle(box);
        Assert.True(layout.LineAt(hx, hy) == 0 && layout.BoxAt(hx, hy) == box && layout.BoxAt(-5, -5) == null, "a header: the card, no line");
        Organigram.Box empty = layout.Boxes.First(b => b.Level == CommandLevel.Sector && b.Units.Count == 0);
        Assert.True(Math.Abs(empty.Height - Organigram.HeaderHeight) < 0.01, "a sector without task forces: its header only");
    }

    // (No zoom or pan: all readable at 100 %) The columns fit the view: as wide as allowed and centred in a wide one, narrower in a
    // narrow one down to MinColumn, wider than the view only then; a campaign without sectors has the theatre's card only, every task force a
    // line in it, its bases a count.
    public static void TheOrganigramFitsTheView()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        int fleets = tree.Fleets.Count();
        Organigram.Layout wide = Organigram.Build(sim.State, tree, 2000);
        List<Organigram.Box> columns = wide.Boxes.Where(b => b.Level == CommandLevel.Fleet).OrderBy(b => b.X).ToList();
        double left = columns.First().X, right = 2000 - (columns.Last().X + columns.Last().Width);
        Assert.True(wide.Column == Organigram.MaxColumn && Math.Abs(left - right) < 1 && wide.Width == 2000, "a wide view: the widest columns, centred");
        double narrowWidth = 2 * Organigram.Margin + fleets * 260 + (fleets - 1) * Organigram.ColumnGap;
        Organigram.Layout narrow = Organigram.Build(sim.State, tree, narrowWidth);
        Assert.True(Math.Abs(narrow.Column - 260) < 0.01 && Math.Abs(narrow.Width - narrowWidth) < 0.01, "a narrower view: narrower columns, still inside it");
        Organigram.Layout tiny = Organigram.Build(sim.State, tree, 600);
        Assert.True(tiny.Column == Organigram.MinColumn && tiny.Width > 600, "too narrow: the narrowest columns, wider than the view (drawn smaller by the view)");

        CampaignSim plain = TestWorld.NewSim();
        Organigram.Layout layout = Organigram.Build(plain.State, plain.State.Command, 1300);
        int groups = plain.State.Command.Nodes.Count(n => n.Level == CommandLevel.TaskForce && plain.State.TaskForces.Any(t => t.Id == n.MoverId));
        int bases = plain.State.Command.Nodes.Count(n => n.Level == CommandLevel.Base && !n.Lost);
        Assert.True(layout.Boxes.Count == 1 && layout.Boxes[0].Level == CommandLevel.Theatre && layout.Boxes[0].Units.Count == groups && layout.Boxes[0].Bases == bases
                    && layout.Links.Count == 0, "no sectors: the theatre's card with every task force, its bases counted");
        Assert.True(!Organigram.Draggable(plain.State, layout.Boxes[0].Units.First()), "nothing to drag without sectors");
    }

    // (Drag a task force's line onto another sector to assign it; only task forces move) A task force dropped on another
    // sector's box goes there (told), on the theatre's under it; on a fleet's box refused with why; a base never moves; its own box or empty
    // space does nothing. The box it would go to: a sector's or the theatre's, not its own.
    public static void DraggingATaskForceAssignsIt()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15");
        CommandNode node = tree.NodeOf(desron.Id), own = tree.Superior(node);
        CommandNode other = tree.SectorNode(own.SectorId == "philippine_sea" ? "sea_of_japan" : "philippine_sea");
        Organigram.Layout layout = Organigram.Build(sim.State, tree, 1300);
        var (ox, oy) = Middle(layout.BoxOf(other.Id));
        var (sx, sy) = Middle(layout.BoxOf(own.Id));
        var (fx, fy) = Middle(layout.BoxOf(tree.FleetNode("7th_fleet_north").Id));
        Assert.True(Organigram.Draggable(sim.State, node.Id) && Organigram.DropTarget(sim.State, layout, node.Id, ox, oy)?.NodeId == other.Id
                    && Organigram.DropTarget(sim.State, layout, node.Id, sx, sy) == null && Organigram.DropTarget(sim.State, layout, node.Id, fx, fy) == null, "where it may go");

        Assert.True(Organigram.Drop(sim.State, layout, node.Id, sx, sy, out bool moved) == null && !moved && node.ParentId == own.Id, "its own box: nothing");
        Assert.True(Organigram.Drop(sim.State, layout, node.Id, -50, -50, out moved) == null && !moved, "empty space: nothing");
        Assert.True(Organigram.Drop(sim.State, layout, node.Id, fx, fy, out moved) is string fleet && fleet.Contains("sector") && !moved && node.ParentId == own.Id, "a fleet's box: why not");
        int told = sim.State.Messages.Count;
        Assert.True(Organigram.Drop(sim.State, layout, node.Id, ox, oy, out moved) == null && moved && node.ParentId == other.Id && sim.State.Messages.Count > told, "another sector: assigned, told");

        layout = Organigram.Build(sim.State, tree, 1300);
        var (tx, ty) = Middle(layout.Boxes[0]);
        Assert.True(Organigram.Drop(sim.State, layout, node.Id, tx, ty, out moved) == null && moved && node.ParentId == tree.Root.Id, "the theatre: under it");
        CommandNode maizuru = tree.NodeOfBase("maizuru");
        CommandNode home = tree.Superior(maizuru);
        Assert.True(!Organigram.Draggable(sim.State, maizuru.Id) && Organigram.Drop(sim.State, layout, maizuru.Id, tx, ty, out moved) is string refused
                    && refused.Contains("bases") && !moved && maizuru.ParentId == home.Id, "a base stays");
    }

    // (Four presets; units held by a direct order stay the player's) The ladder as run: nothing automatic, the bases, the sectors
    // with their task forces (not the fleets, nor the task forces given to no sector), everything; the preset the tree is at known; a task force
    // taken by a direct order (Detach) stays the player's through every release, and is counted in what the player reads; the hand-over
    // follows at the next Sync.
    public static void PresetsReleaseTheLadder()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        Assert.True(CommandPresets.Current(tree) == CommandPreset.AllDirect, "a new game: all direct control");
        TaskForce desron = Group(sim, "DESRON 15");
        tree.AssignToSector(state, desron.Id, null);
        var groups = new HashSet<int>(state.TaskForces.Select(t => t.Id));
        List<CommandNode> tfs = tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && groups.Contains(n.MoverId)).ToList();
        List<CommandNode> bases = tree.Nodes.Where(n => n.Level == CommandLevel.Base && !n.Lost).ToList();
        List<CommandNode> inSectors = tfs.Where(n => tree.SectorOf(n) != null).ToList();
        CommandNode own = tree.NodeOf(desron.Id);
        Assert.True(inSectors.Count > 1 && bases.Count > 0, "the world has groups in sectors and bases");

        CommandPresets.Apply(state, CommandPreset.ReleaseBases);
        Assert.True(bases.All(tree.Automatic) && !tfs.Any(tree.Automatic) && !tree.Fleets.Any(tree.Automatic)
                    && CommandPresets.Current(tree) == CommandPreset.ReleaseBases, "Release bases");
        CommandPresets.Apply(state, CommandPreset.ReleaseSectors);
        Assert.True(bases.All(tree.Automatic) && inSectors.All(tree.Automatic) && !tree.Automatic(own) && !tree.Fleets.Any(tree.Automatic)
                    && tree.Fleets.SelectMany(tree.SectorsOf).All(tree.Automatic) && CommandPresets.Current(tree) == CommandPreset.ReleaseSectors,
            "Release sectors: their task forces too, not the fleets nor the theatre's own");
        tree.Sync(state);
        Assert.True(inSectors.All(n => n.WasAutomatic), "handed over at the next look");

        // (One taken by a direct order: it stays the player's.)
        CommandNode held = inSectors[0];
        Assert.True(tree.Detach(state, held.MoverId) && held.Detached && !tree.Automatic(held), "taken by a direct order");
        string text = CommandPresets.Apply(state, CommandPreset.ReleaseEverything);
        Assert.True(tfs.Where(n => n != held).All(tree.Automatic) && tree.Automatic(own) && tree.Fleets.All(tree.Automatic) && bases.All(tree.Automatic),
            "Release everything: the fleets and the theatre's own too");
        Assert.True(held.Detached && !tree.Automatic(held) && text.Contains("1 task force you hold by a direct order stays yours"), "the held one stays the player's, said");
        Assert.True(CommandPresets.Current(tree) == CommandPreset.ReleaseEverything, "known with a held one");

        CommandPresets.Apply(state, CommandPreset.AllDirect);
        Assert.True(!tfs.Any(tree.Automatic) && !bases.Any(tree.Automatic) && !tree.Nodes.Any(tree.Automatic) && CommandPresets.Current(tree) == CommandPreset.AllDirect, "All direct control");
        Assert.True(held.Detached, "the held one untouched (its Release to commander is the player's)");
        tree.Set(tree.SectorNode("sea_of_japan"), Automation.Automatic);
        Assert.True(CommandPresets.Current(tree) == null, "set node by node: no preset");
    }
}
