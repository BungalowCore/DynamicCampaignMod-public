using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.AI;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using Newtonsoft.Json.Linq;

// (Rework M1a, Career mode) Career's core: the mode in the state and saves (old saves
// Theatre Commander), the player's post (one node of F's tree: a task force, a task group, a sector...), everything outside it run by the AI
// commanders, the one scope check (Sim/Career), battles outside his command left to their commanders, the side's AI buying below Vice Admiral,
// no Admiralty offers, standing orders from the sector's commander.
internal static class CareerTests
{
    private static readonly Dictionary<string, CampaignDefinition> Definitions = new Dictionary<string, CampaignDefinition>();

    private static CampaignDefinition Pacific =>
        Definitions.TryGetValue("p", out CampaignDefinition d) ? d : Definitions["p"] = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));

    private static readonly GeoPoint OpenSea = new GeoPoint(39.5, 134.5);

    // The tests' world with Pacific 1985's fleets and sectors (as RegionCommandTests), nothing of red's at sea, red's AI asleep; a Career
    // campaign unless `career` is false (its post given by default at the first look, Career.Sync).
    private static CampaignSim World(bool career = true, Action<CampaignDefinition> edit = null)
    {
        CampaignSim sim = TestWorld.NewSim(c =>
        {
            c.fleets = Pacific.fleets;
            c.sectors = Pacific.sectors;
            edit?.Invoke(c);
        });
        sim.State.TaskForces.RemoveAll(t => t.SideId == "red" && t.AtSea);
        sim.AI.Memory("red").NextPlan = DateTime.MaxValue;
        sim.State.Sectors = SectorMap.For(Pacific);
        if (career)
            sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        return sim;
    }

    private static TaskForce Group(CampaignSim sim, string name) => sim.State.TaskForces.First(t => t.Name == name);

    private static CommandNode NodeOf(CampaignSim sim, TaskForce group) => sim.State.Command.NodeOf(group.Id);

    private static void Post(CampaignSim sim, CommandNode node)
    {
        string refused = Career.SetPlayerNode(sim.State, node);
        Assert.True(refused == null, refused);
    }

    private static void Theatre(CampaignSim sim)
    {
        sim.State.Mode = CampaignMode.TheatreCommander;
        sim.State.Command.PlayerNodeId = 0;
        sim.State.Command.Sync(sim.State);
    }

    // A group of ours put at sea at `at`, on patrol there.
    private static void AtSea(CampaignSim sim, TaskForce group, GeoPoint at)
    {
        sim.Orders.Sortie(group);
        group.Position = at;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        sim.Missions.Patrol(group, at);
    }

    // The mode chosen at the start (Career always the new rules), saved and loaded with the post; an older save (no Mode, no post) loads as
    // Theatre Commander with the whole tree the player's; a test's or tool's state is Theatre Commander unless it asks.
    public static void ModeIsSavedAndOldSavesAreTheatreCommander()
    {
        CampaignSim sim = World();
        CampaignState fresh = StateFactory.Create(sim.State.Definition, sim.Catalog, new StartOptions { Mode = CampaignMode.Career });
        Assert.True(fresh.Mode == CampaignMode.Career && fresh.NewRules, "Career: the new rules");
        CampaignState plain = StateFactory.Create(sim.State.Definition, sim.Catalog);
        Assert.True(plain.Mode == CampaignMode.TheatreCommander && !plain.NewRules, "by default: Theatre Commander, the classic rules (tests)");

        CommandTree tree = sim.State.Command;
        CommandNode post = tree.PlayerNode;
        Assert.True(post != null && post.Level == CommandLevel.TaskForce, "a Captain's task force by default");
        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "M1a", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        string saved = CampaignSave.Write(sim.State, header);
        CampaignState loaded = CampaignSave.Read(saved, sim.State.Definition, out _, out string refused);
        Assert.True(loaded != null, refused);
        Assert.True(loaded.Mode == CampaignMode.Career && loaded.Command.PlayerNodeId == post.Id, "the mode and the post kept");
        Assert.True(CampaignSave.Write(loaded, header) == saved, "saved again: the same");

        JObject root = JObject.Parse(saved);
        var state = (JObject)root["State"];
        state.Remove("Mode");
        ((JObject)state["Command"]).Remove("PlayerNodeId");
        CampaignState old = CampaignSave.Read(root.ToString(Newtonsoft.Json.Formatting.None), sim.State.Definition, out _, out refused);
        Assert.True(old != null, refused);
        var again = new CampaignSim(old, sim.Nav, sim.Catalog);
        again.State.Command.Sync(again.State);
        Assert.True(again.State.Mode == CampaignMode.TheatreCommander && !Career.On(again.State) && again.State.Command.PlayerNodeId == 0, "an older save: Theatre Commander, no post");
        Assert.True(again.State.TaskForces.Where(t => t.SideId == "blue").All(t => Career.Commands(again.State, t)), "an older save: every group the player's");
    }

    // (Orders only inside the command) A Captain's post: his task force his (Manual, whatever its setting), every other group and
    // base outside it run by its commanders (Automatic) and read-only, said so ("sector", never "region"); no split of his task force, no
    // exchange of ships with another commander's group. In Theatre Commander every check is "one of ours".
    public static void APostScopesTheOrders()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15"), other = Group(sim, "Escort Flotilla 3");
        Post(sim, NodeOf(sim, desron));
        Assert.True(Career.Commands(sim.State, desron) && !Career.Commands(sim.State, other), "his task force only");
        Assert.True(tree.Effective(NodeOf(sim, other)) == Automation.Automatic, "the rest Automatic");
        tree.Set(NodeOf(sim, desron), Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(!tree.Automatic(NodeOf(sim, desron)), "his post stays his whatever its setting");
        string text = Career.OutsideText(sim.State, other);
        Assert.True(text != null && text.StartsWith("Outside your command") && text.IndexOf("region", StringComparison.OrdinalIgnoreCase) < 0, text);
        Assert.True(Career.OutsideText(sim.State, desron) == null, "his own: no line");
        Assert.True(!Career.CommandsBase(sim.State, "maizuru") && Career.OutsideBaseText(sim.State, "maizuru") != null, "a base outside: read-only");
        Assert.True(!Career.MaySplit(sim.State, desron) && !Career.MayExchange(sim.State, desron, other), "no split, no exchange with another commander's group");
        Assert.True(Career.AssignRefused(sim.State, desron.Id, "sea_of_japan") != null, "a Captain assigns nothing");

        Theatre(sim);
        Assert.True(Career.Commands(sim.State, other) && Career.CommandsBase(sim.State, "maizuru") && Career.MaySplit(sim.State, desron)
                    && Career.AssignRefused(sim.State, desron.Id, "sea_of_japan") == null && Career.OutsideText(sim.State, other) == null, "Theatre Commander: everything");
    }

    // The rank ladder (section 5's table), a sector's post (its task forces and bases his), a task group's (2-3 task forces of one sector, Career
    // only, the new level saved by name), and who hears "needs orders": the player for what is under his post, another commander for the rest.
    public static void SectorAndTaskGroupPosts()
    {
        Assert.True(Career.LevelOf(0) == CommandLevel.TaskForce && Career.LevelOf(1) == CommandLevel.TaskGroup && Career.LevelOf(2) == CommandLevel.Sector
                    && Career.LevelOf(3) == CommandLevel.Fleet && Career.LevelOf(4) == CommandLevel.Theatre && Career.LevelOf(5) == CommandLevel.Theatre, "the ladder");
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sector = tree.SectorNode("sea_of_japan");
        Post(sim, sector);
        var inside = tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.SectorOf(n) == sector).ToList();
        var outside = tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.SectorOf(n) != sector).ToList();
        Assert.True(inside.Count > 0 && outside.Count > 0, "groups in and out of the sector");
        Assert.True(inside.All(n => Career.Commands(sim.State, sim.State.TaskForces.First(t => t.Id == n.MoverId)))
                    && outside.All(n => !Career.Commands(sim.State, sim.State.TaskForces.First(t => t.Id == n.MoverId))), "the sector's groups his, the others not");
        Assert.True(tree.Nodes.Where(n => n.Level == CommandLevel.Base && !n.Lost).All(n => Career.CommandsBase(sim.State, n.BaseId) == (tree.SectorOf(n) == sector)), "its bases his");

        TaskForce desron = Group(sim, "DESRON 15"), flotilla = Group(sim, "Escort Flotilla 3"), third = Group(sim, "Escort Flotilla 2");
        Theatre(sim);
        Assert.True(tree.FormTaskGroup(sim.State, new[] { desron.Id, flotilla.Id }, "TG 1", out _) != null, "Theatre Commander: no task groups");
        sim.State.Mode = CampaignMode.Career;
        Assert.True(tree.AssignToSector(sim.State, desron.Id, "sea_of_japan") == null && tree.AssignToSector(sim.State, flotilla.Id, "sea_of_japan") == null, "both in one sector");
        Assert.True(tree.FormTaskGroup(sim.State, new[] { desron.Id }, "TG 1", out _) != null, "one task force is no task group");
        Assert.True(tree.FormTaskGroup(sim.State, new[] { desron.Id, flotilla.Id, third.Id, Group(sim, "CVBG Kitty Hawk").Id }, "TG 1", out _) != null, "four is too many");
        string refused = tree.FormTaskGroup(sim.State, new[] { desron.Id, flotilla.Id }, "TG 1", out CommandNode group);
        Assert.True(refused == null && group.Level == CommandLevel.TaskGroup && group.ParentId == sector.Id, refused ?? "under its sector");
        Assert.True(NodeOf(sim, desron).ParentId == group.Id && tree.SectorOf(NodeOf(sim, desron)) == sector, "its task forces under it, still in the sector");
        Post(sim, group);
        Assert.True(Career.Commands(sim.State, desron) && Career.Commands(sim.State, flotilla) && !Career.Commands(sim.State, third), "the task group's two his");

        // (A task force under his task group released to its commander: he hears its "needs orders"; one outside, its sector's commander.)
        tree.Set(NodeOf(sim, flotilla), Automation.Automatic);
        tree.Sync(sim.State);
        Assert.True(tree.Automatic(NodeOf(sim, flotilla)) && tree.HandlerOf(NodeOf(sim, flotilla)) == null, "his released group tells him");
        Assert.True(tree.HandlerOf(NodeOf(sim, third)) != null, "another commander's tells its own superior");

        var header = new CampaignSave.Header { CampaignId = sim.State.Definition.Id, CampaignName = sim.State.Definition.name, Name = "M1a", PlayerSideId = "blue", CampaignTime = sim.State.Now };
        CampaignState loaded = CampaignSave.Read(CampaignSave.Write(sim.State, header), sim.State.Definition, out _, out refused);
        Assert.True(loaded?.Command.Node(group.Id)?.Level == CommandLevel.TaskGroup && loaded.Command.PlayerNodeId == group.Id, refused ?? "the task group saved");
    }

    // ((Leave to commander uses the Deploy tab's changes too) STAY OUT with the screen's deployment:
    // his group and his field's aircraft taken out of it whatever he ticked, the other commander's group fought where he placed it; only his
    // units left ticked: refused, nothing settled.
    public static void StayOutUsesTheScreensDeploymentWithoutHisUnits()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15"), other = Group(sim, "Escort Flotilla 3");
        Squadron squadron = sim.State.Squadrons.First(s => s.SideId == "blue" && s.Airframes.Count > 0 && tree.NodeOfBase(s.BaseId) != null && sim.State.IsPlayerSide(sim.State.OwnerOf(s.BaseId)));
        CommandNode field = tree.NodeOfBase(squadron.BaseId);
        Post(sim, field);
        tree.Move(NodeOf(sim, desron), field);
        AtSea(sim, desron, OpenSea);
        AtSea(sim, other, GeoPoint.Offset(OpenSea, 0, 20));
        Assert.True(Career.Commands(sim.State, desron) && !Career.Commands(sim.State, other) && Career.CommandsBase(sim.State, squadron.BaseId), "DESRON and the field his, the flotilla not");
        TaskForce frunze = Group(sim, "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(other.Position, 90, 10);
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        while (frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);
        var theirs = new Engagement { Id = 84, Point = other.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        theirs.Contacts.Add(other);
        theirs.Contacts.Add(frunze);
        sim.State.PendingEngagement = theirs;
        Assert.True(CommandBattles.JoinAsked(sim, theirs), "his group in reach: STAY OUT on the screen");

        GeoPoint placed = GeoPoint.Offset(other.Position, 0, 3);
        Deployment Chosen(bool withOther)
        {
            var chosen = new Deployment();
            chosen.TaskForces.Add(desron);
            chosen.Placements[desron.Id] = new Placement { Position = desron.Position, Waypoint = frunze.Position };
            chosen.DispersedIds.Add(desron.Id);
            chosen.Sorties.Add(new AirfieldSortie { Squadron = squadron, UnitIni = squadron.Airframes[0].UnitIni, Count = 2 });
            if (withOther)
            {
                chosen.TaskForces.Add(other);
                chosen.Placements[other.Id] = new Placement { Position = placed, Waypoint = frunze.Position };
            }
            return chosen;
        }

        Assert.True(CommandBattles.NothingLeftDeployed(sim, theirs, Chosen(false)) && sim.State.PendingEngagement == theirs,
                    "only his group and his field's aircraft ticked: nothing left, refused");
        Deployment deployed = Chosen(true);
        int reports = sim.State.Reports.Count;
        Assert.True(CommandBattles.Settle(sim, theirs, deployed) != null, "he stays out: left to its commanders");
        Assert.True(deployed.TaskForces.SequenceEqual(new[] { other }) && deployed.Sorties.Count == 0 && !deployed.Placements.ContainsKey(desron.Id)
                    && !deployed.DispersedIds.Contains(desron.Id) && deployed.Placements[other.Id].Position.Equals(placed),
                    "his group and field taken out, the flotilla where he placed it");
        Assert.True(sim.State.PendingEngagement == null && sim.State.Reports.Count > reports, "fought and reported");
        Assert.True(sim.State.Reports.Skip(reports).All(r => r.Sides["blue"].Present.All(p => !p.Contains(desron.Name)) && r.Sides["blue"].Present.Any(p => p.Contains(other.Name))),
                    $"without his group: {string.Join("; ", sim.State.Reports.Skip(reports).SelectMany(r => r.Sides["blue"].Present))}");
    }

    // (The player plays only their command's battles; a mixed one is theirs, the others' groups under the game's AI) A contact of other commanders'
    // groups only is theirs: never asked, settled at once (auto-resolved, reported). One with his group in it is his. In Theatre Commander
    // nothing changes.
    public static void BattlesOutsideTheCommandAreLeftToTheirCommanders()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15"), other = Group(sim, "Escort Flotilla 3");
        Post(sim, NodeOf(sim, desron));
        AtSea(sim, desron, OpenSea);
        AtSea(sim, other, GeoPoint.Offset(OpenSea, 0, 20));
        TaskForce frunze = Group(sim, "Frunze Group");
        sim.Orders.Sortie(frunze);
        frunze.Position = GeoPoint.Offset(other.Position, 90, 10);
        frunze.Route.Clear();
        frunze.LeavingPortUntil = default;
        while (frunze.Ships.Count > 1)
            frunze.Ships.RemoveAt(frunze.Ships.Count - 1);

        var theirs = new Engagement { Id = 81, Point = other.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        theirs.Contacts.Add(other);
        theirs.Contacts.Add(frunze);
        var mixed = new Engagement { Id = 82, Point = other.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        mixed.Contacts.Add(desron);
        mixed.Contacts.Add(other);
        mixed.Contacts.Add(frunze);
        Assert.True(!CommandBattles.PlayersBattle(sim.State, theirs) && CommandBattles.Commanders(sim.State, theirs) && !CommandBattles.Asks(sim, theirs), "another commander's: not his");
        Assert.True(CommandBattles.PlayersBattle(sim.State, mixed) && !CommandBattles.Commanders(sim.State, mixed), "with his group: his to play");

        // (The mixed battle's other commanders' groups named on the contact screen. ((Allied battle AI) They fight beside him: the line says so, word for word, with the flotilla's sector's commander.)
        string line = CommandBattles.OutsideCommandLine(sim.State, mixed);
        Assert.True(line != null && line.Contains(other.Name) && !line.Contains(desron.Name) && line.StartsWith("Under other commanders, fighting beside you in this battle: ")
                    && line.EndsWith(".") && !line.Contains("yours to command"), line ?? "no line");

        // ((A ship of his was dragged into an auto-resolve; the player chooses whether to join that battle) His
        // group 20 nm off is in reach of it: never settled over his head, it waits for his word, the screen's line naming his group; staying
        // out (Settle) fights it without his group. Out of reach, it is left to its commanders as before.
        Assert.True(CommandBattles.JoinAsked(sim, theirs) && !CommandBattles.LeaveToCommanders(sim, theirs) && sim.State.Reports.Count == 0,
                    "his group in reach: it waits for him, nothing fought");
        string join = CommandBattles.JoinLine(sim, theirs);
        Assert.True(join != null && join.Contains(desron.Name) && join.Contains("STAY OUT") && CommandBattles.JoinLine(sim, mixed) == null, join ?? "no line");
        int reports = sim.State.Reports.Count, told = sim.State.Messages.Count;
        Assert.True(CommandBattles.Settle(sim, theirs) != null, "he stays out: left to its commanders");
        Assert.True(sim.State.PendingEngagement == null && sim.State.Reports.Count > reports, "fought and reported");
        Assert.True(sim.State.Reports.Skip(reports).All(r => r.Sides["blue"].Present.All(p => !p.Contains(desron.Name)) && r.Sides["blue"].Present.Any(p => p.Contains(other.Name))),
                    $"without his group: {string.Join("; ", sim.State.Reports.Skip(reports).SelectMany(r => r.Sides["blue"].Present))}");
        Assert.True(sim.State.Service.Awards.Count == 0, "and no award for a battle he stayed out of");
        AtSea(sim, desron, GeoPoint.Offset(OpenSea, 180, 600));
        var far = new Engagement { Id = 83, Point = other.Position, At = sim.State.Now, PlayerSideId = "blue", EnemySideId = "red" };
        far.Contacts.Add(other);
        far.Contacts.Add(frunze);
        Assert.True(!CommandBattles.JoinAsked(sim, far), "his group 600 nm off: not asked");
        Assert.True(sim.State.Reports.Skip(reports).All(r => r.Seen && r.OtherCommanders), "kept in the history, not brought up one by one");
        Assert.True(sim.State.Messages.Skip(told).All(m => m.Level == MessageLevel.Routine && m.Stop == FastForwardStop.None), "its notices routine lines");

        Theatre(sim);
        Assert.True(CommandBattles.PlayersBattle(sim.State, theirs) && !CommandBattles.Commanders(sim.State, theirs), "Theatre Commander: every contact the player's, as before");
    }

    // (The side's AI buys ships and aircraft below Vice Admiral, the shipyard hidden there) Below Vice Admiral the player orders
    // nothing (the reason said) and his side's AI buys with its points; from Vice Admiral the shipyard is his and the AI buys nothing for him.
    public static void TheSidesAiBuysBelowViceAdmiral()
    {
        // (Pacific 1985's ranks, a small catalogue and depots, as ShipyardTests'.)
        CampaignSim sim = World(edit: c =>
        {
            c.ranks = Pacific.ranks;
            c.catalogue.Add(new CatalogueEntry { unit = "usn_ff_knox_84", side = "blue", nation = "US", tier = 0 });
            c.catalogue.Add(new CatalogueEntry { unit = "jmsdf_dd_yamagumo", side = "blue", nation = "Japan", tier = 0 });
            c.catalogue.Add(new CatalogueEntry { unit = "usaf_f-15c", side = "blue", nation = "US", tier = 0, aircraft = true });
            c.Base("yokosuka").depot = true;
            c.Base("atsugi").port = "yokosuka";
            c.Base("vladivostok").depot = true;
        });
        CampaignState state = sim.State;
        state.Points["blue"] = 5000;
        // ((Rework G6: only the theatre commander buys, anyone lower asks; only the player has credits) A Captain asks; the
        // side's AI buys nothing in Career.)
        Assert.True(Career.Asks(state) && Career.ShipyardRefused(state) is string why && why.Contains("theatre commander"), "a Captain: he asks");
        CatalogueEntry entry = state.Definition.catalogue.First(e => e.side == "blue" && !e.aircraft && !e.ground && e.tier == 0);
        Assert.True(sim.Shipyards.Order(entry) == Career.ShipyardRefused(state), "his order refused, said why");
        sim.Shipyards.Update();
        Assert.True(state.PointsOf("blue") == 5000 && !state.BuildOrders.Any(o => o.SideId == "blue"), $"his side's AI buys nothing ({state.PointsOf("blue")} points left)");

        // (The post, not the rank nor renown, buys: the theatre's.)
        state.Renown["blue"] = 20000;
        state.CareerProgress.Rank = Career.ShipyardRank;
        Assert.True(Career.Asks(state), "not by rank or renown: by the post");
        state.Renown["blue"] = 0;
        Assert.True(Career.SetPlayerNode(state, state.Command.Root, tell: false) == null, "(the theatre's post)");
        Assert.True(!Career.Asks(state) && Career.ShipyardRefused(state) == null, "the theatre: the shipyard his");
        Assert.True(sim.Shipyards.Order(entry) == null, "his own order taken");

        Theatre(sim);
        state.Renown["blue"] = 0;
        state.Ranks.Remove("blue");
        Assert.True(!Career.Asks(state) && Career.ShipyardRefused(state) == null, "Theatre Commander: the shipyard as ever");
    }

    // ((Rework G4; the Admiralty's offers were hidden in Career until G) In Career the Admiralty goes by his post: a task
    // force's looks for orders on their own as ever, never offers it the operations board (a fleet's or the theatre's: CareerOrdersTests);
    // Theatre Commander's as before.
    public static void TheAdmiraltyGoesByThePostInCareer()
    {
        CampaignSim sim = World();
        CampaignState state = sim.State;
        state.NextOperation = state.Now;
        state.NextIntelWatch = state.Now;
        Assert.True(state.Command.PlayerNode?.Level == CommandLevel.TaskForce, "(a task force's post by default)");
        sim.Admiralty.Update(0.1);
        Assert.True(state.NextIntelWatch > state.Now, "orders on their own looked for");
        Assert.True(state.NextOperation == state.Now && !state.Operations.Any(o => o.SideId == "blue"), "no board for a task force");

        Theatre(sim);
        sim.Admiralty.Update(0.1);
        Assert.True(state.NextOperation > state.Now && state.NextIntelWatch > state.Now, "Theatre Commander: as before");
    }

    // (Standing orders from the sector commander (F3 jobs) shown in MISSION, no penalty) A Captain under a sector its commander
    // runs gets one of its jobs, told once and shown as "Orders from <commander>: <job>" for his group; a sector's post gets none; Theatre
    // Commander none.
    public static void StandingOrdersComeFromTheSector()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce flotilla = Group(sim, "Escort Flotilla 3"), other = Group(sim, "DESRON 15");
        CommandNode post = NodeOf(sim, flotilla);
        Post(sim, post);
        CommandNode sector = tree.SectorOf(post);
        Assert.True(sector != null && tree.Automatic(sector), "its sector run by its commander");
        sim.AI.CommandNow();
        string text = Career.StandingText(sim.State, post);
        Assert.True(post.StandingFrom == sector.Id && text != null && text.StartsWith("Orders from") && text.Contains(sector.Commander), text ?? "no order");
        Assert.True(post.StandingWhat != null, $"a job given: {text}");
        Assert.True(sim.State.Messages.Any(m => m.Text == text), "told");
        Assert.True(Career.StandingTextFor(sim.State, flotilla) == text && Career.StandingTextFor(sim.State, other) == null, "shown for his group only");
        int told = sim.State.Messages.Count(m => m.Text == text);
        sim.AI.CommandNow();
        Assert.True(sim.State.Messages.Count(m => m.Text == text) == told, "told once");

        Post(sim, sector);
        sim.AI.CommandNow();
        Assert.True(sector.StandingFrom == 0 && Career.StandingTextFor(sim.State, flotilla) == null, "a sector's post: none");

        Theatre(sim);
        Assert.True(Career.StandingTextFor(sim.State, flotilla) == null, "Theatre Commander: none");
    }

    // (M1a) A task group exists only as the player's post: left, it is broken up (its task forces back under the sector);
    // a split never grows it past three; presets read in Career as they apply (inside the post only), so one is lit after it is applied.
    public static void TaskGroupsAreBrokenUpAndCapped()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode sector = tree.SectorNode("sea_of_japan");
        TaskForce a = Group(sim, "DESRON 15"), b = Group(sim, "Escort Flotilla 3"), c = Group(sim, "Escort Flotilla 2");
        foreach (TaskForce g in new[] { a, b, c })
            Assert.True(tree.AssignToSector(sim.State, g.Id, "sea_of_japan") == null, "in one sector");
        Assert.True(tree.FormTaskGroup(sim.State, new[] { a.Id, b.Id, c.Id }, "TG 1", out CommandNode group) == null, "three form one");
        Post(sim, group);
        // (A split of one of its three: the new group under the sector, not the task group.)
        CommandNode source = NodeOf(sim, a);
        Assert.True(tree.ParentForNew(source) == sector.Id, "a fourth goes to the sector");
        Post(sim, NodeOf(sim, a));
        Assert.True(tree.Node(group.Id) == null && NodeOf(sim, b).ParentId == sector.Id && NodeOf(sim, c).ParentId == sector.Id, "the task group left is broken up");

        // (A sector's post: Release bases applied to its bases only, and lit; the bases outside it, its commanders', don't count.)
        Post(sim, sector);
        Assert.True(CommandPresets.Apply(sim.State, CommandPreset.ReleaseBases) != null && CommandPresets.Current(tree) == CommandPreset.ReleaseBases,
                    "the preset applied is lit (inside the post only)");
    }

    // In Career a raid on a base outside the player's command is a routine line in the log: no alert, no stop; on one of his
    // command's, or in Theatre Commander, the alert as before.
    public static void RaidsOutsideTheCommandDontAlert()
    {
        CampaignSim sim = World();
        Post(sim, NodeOf(sim, Group(sim, "DESRON 15")));
        Squadron badgers = sim.State.Squadrons.First(s => s.Name == "Cam Ranh Air Group");
        badgers.BaseId = "longtian";
        BaseDefinition kadena = sim.State.Definition.Base("kadena");
        Assert.True(!Career.CommandsBase(sim.State, kadena.id), "Kadena outside his command");
        var raid = new Flight
        {
            Id = sim.State.NextId(), Name = "Badger 1", SideId = "red", Nation = "Soviet", SquadronId = badgers.Id, UnitIni = "wp_tu-16k", LoadoutName = "LandAttack",
            Position = GeoPoint.Offset(sim.State.Position(kadena), 270, 750), SpeedKnots = 450, FuelNm = 3000, MaxFuelNm = 3000,
        };
        foreach (Airframe frame in badgers.Airframes.Take(2))
        {
            frame.Status = AirframeStatus.Airborne;
            raid.Airframes.Add(frame);
        }
        raid.Weapons["tlam"] = 4;
        sim.State.Flights.Add(raid);
        Assert.True(sim.Missions.StrikeBase(raid, kadena) == null, "the raid flies at Kadena");
        sim.Strikes.WarnRaids();
        SideMessage told = sim.State.Messages.LastOrDefault(m => m.SideId == "blue" && m.Text.StartsWith("Raid inbound"));
        // ((1.0.5, B1: met in strength) No longer "Outside your command: its commanders meet it.": who goes is its
        // commanders' own line, AlliedRaidTests.)
        Assert.True(told != null && !told.Raid && told.Level == MessageLevel.Routine && told.Stop == FastForwardStop.None && !told.Text.Contains("meet it")
                    && !told.Text.Contains("Outside your command"), told?.Text ?? "not told at all");

        Theatre(sim);
        sim.State.RaidsWarned.Clear();
        sim.Strikes.WarnRaids();
        Assert.True(sim.State.Messages.Any(m => m.SideId == "blue" && m.Raid && m.Level == MessageLevel.Alert), "Theatre Commander: the alert");
    }

    // ((Audit L35, L36) Outside the post: an alert line left at a field he no longer commands stands down, told (he can't delete it there); a
    // group's low fuel is a routine line with no stop; his own group's the notice and the stop as before.)
    public static void WhatLiesOutsideThePostNeitherRunsOnNorStops()
    {
        CampaignSim sim = World();
        TaskForce desron = Group(sim, "DESRON 15"), other = Group(sim, "Escort Flotilla 3");
        Post(sim, NodeOf(sim, desron));
        Assert.True(!Career.CommandsBase(sim.State, "kadena"), "(Kadena outside his command)");
        sim.State.AlertLines.Add(new AlertLine { Id = sim.State.NextId(), BaseId = "kadena", UnitIni = "usaf_f-15c", LoadoutName = "AirToAir", Count = 2 });
        sim.Alerts.Update();
        Assert.True(sim.State.AlertLines.Count == 0 && sim.State.PendingFlights.All(p => p.AlertLineId == 0)
                    && sim.State.Messages.Any(m => m.Level == MessageLevel.Routine && m.Text.Contains("stood down, the field no longer in your command")), "the line stood down, told");
        foreach (TaskForce group in new[] { desron, other })
        {
            AtSea(sim, group, OpenSea);
            foreach (Hull ship in group.Ships)
                ship.Fuel = 0.2501;
            group.FuelWarned = 0.5;
            sim.Logistics.Burn(group, 200);
        }
        SideMessage his = sim.State.Messages.Last(m => m.Text.StartsWith("DESRON 15: fuel down to")), theirs = sim.State.Messages.Last(m => m.Text.StartsWith("Escort Flotilla 3: fuel down to"));
        Assert.True(his.Level == MessageLevel.Notice && his.Stop == FastForwardStop.LowFuel, "his own group: the notice and the stop");
        Assert.True(theirs.Level == MessageLevel.Routine && theirs.Stop == FastForwardStop.None, "another commander's: a routine line, no stop");
    }

    // Commanders in Career: the player's post has none of its own (its commander to the reserve); a post outside his command is filled at
    // once by its superiors; he relieves nobody outside it, nor gives a trait; presets and drags touch only what is inside it.
    public static void CommandersOutsideThePostAreTheirSuperiors()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        TaskForce desron = Group(sim, "DESRON 15"), other = Group(sim, "Escort Flotilla 3");
        Post(sim, NodeOf(sim, desron));
        Assert.True(Commanders.PersonOf(sim.State, NodeOf(sim, desron)) == null, "his post: no other commander");
        CommandNode outside = NodeOf(sim, other);
        Assert.True(Commanders.PersonOf(sim.State, outside) != null, "another post's commander");
        Assert.True(Commanders.Relieve(sim.State, outside) != null, "not his to relieve");
        Commanders.Lose(sim.State, outside, "her flagship");
        Assert.True(Commanders.PersonOf(sim.State, outside) != null && Commanders.StaffOf(sim.State).ReplacementFor(outside.Id) == null, "filled at once by its superiors");
        Assert.True(!Commanders.UnderPlayer(sim.State, Commanders.PersonOf(sim.State, outside)), "no trait for a commander outside his post");

        Automation before = outside.Setting;
        CommandPresets.Apply(sim.State, CommandPreset.AllDirect);
        Assert.True(outside.Setting == before && tree.Automatic(outside), "a preset leaves what is outside his post alone");
        Assert.True(!Organigram.Draggable(sim.State, outside.Id), "no drag outside his post");
    }

    // (The organigram: every sector that can take it is outlined) A drag's marks say what its drop will: a sector's commander assigns
    // nothing, so nothing drags; a fleet's takes a task force to its own sectors only, never another fleet's nor the Theatre, and those are
    // neither outlined nor named while it is dragged.
    public static void ADragMarksOnlyWhatThePostMayAssign()
    {
        CampaignSim sim = World();
        CommandTree tree = sim.State.Command;
        CommandNode node = NodeOf(sim, Group(sim, "DESRON 15")), own = tree.Superior(node), fleet = tree.FleetOf(node);
        CommandNode mine = tree.SectorsOf(fleet).First(s => s != own), theirs = tree.Fleets.Where(f => f != fleet).SelectMany(f => tree.SectorsOf(f)).First();
        Post(sim, own);
        Assert.True(!Organigram.Draggable(sim.State, node.Id), "a sector's post assigns nothing: its lines don't drag");
        Post(sim, fleet);
        Organigram.Layout layout = Organigram.Build(sim.State, tree, 1300);
        Assert.True(Organigram.Draggable(sim.State, node.Id), "a fleet's post drags its own");
        Assert.True(Organigram.CanTake(sim.State, layout.BoxOf(mine.Id), node.Id), "its fleet's other sector: outlined");
        Assert.True(!Organigram.CanTake(sim.State, layout.BoxOf(own.Id), node.Id), "the one it is in: not");
        Assert.True(!Organigram.CanTake(sim.State, layout.BoxOf(theirs.Id), node.Id), "another fleet's sector: not");
        Assert.True(!Organigram.CanTake(sim.State, layout.BoxOf(tree.Root.Id), node.Id), "the Theatre, above his post: not");
        Organigram.Box other = layout.BoxOf(theirs.Id), good = layout.BoxOf(mine.Id);
        Assert.True(Organigram.DropTarget(sim.State, layout, node.Id, other.X + 5, other.Y + 5) == null && Organigram.DropTarget(sim.State, layout, node.Id, good.X + 5, good.Y + 5) == good, "named only over one it can go to");
    }
}
