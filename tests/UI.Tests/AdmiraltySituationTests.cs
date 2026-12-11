using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// (1.0.5, C3) The Admiralty's Situation tab over
// the real East Asia 1985 campaign: its lines in Career (a fleet post, a sector post) and Theatre Commander, his own post first, a node under his direct
// control left out; the OPERATION column the old band's data; LAST 3 DAYS and the card's last three; selection and Show on map; the three figures and
// the tab's note; the old band gone from the Command tab; the fog; idle ticks; the tab laid out at the window's real bounds with the longest real texts;
// and a real campaign run two days, its rows printed.
internal static class AdmiraltySituationTests
{
    private sealed class Pictures : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public ImageSource Portrait(string file) { Lookups++; return file == null ? null : _image; }
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) { Lookups++; return path == null ? null : _image; }
        public ImageSource Flag(string nation) => null;
        public ImageSource Profile(string unitIni) => null;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
    }

    private static readonly Dictionary<string, CampaignDefinition> Real = new Dictionary<string, CampaignDefinition>();
    private static readonly Dictionary<string, NavGrid> Navs = new Dictionary<string, NavGrid>();
    private static readonly GeoPoint North = new GeoPoint(39.5, 134.5);

    private static CampaignDefinition Def(string id) => Real.TryGetValue(id, out CampaignDefinition d) ? d : Real[id] = CampaignDefinition.Load(TestPaths.Campaign(id));
    private static NavGrid Nav(string id) => Navs.TryGetValue(id, out NavGrid n) ? n : Navs[id] = new NavGrid(Heightmap.Load(Def(id).bounds, TestPaths.Heightmap).Carve(Def(id).straits), Def(id).bounds);

    // Theatre Commander (every fleet, sector and group on Automatic), or Career at a post of `level` (everything else on Automatic); no operation of the
    // staff's or the side AI's in the way.
    private static CampaignSim NewSim(CommandLevel? career = null, string id = "east_asia_1985")
    {
        var catalog = SnapshotCatalog.Load(Def(id).start.Year < 1980 ? 1972 : 1985);
        var sim = new CampaignSim(StateFactory.Create(Def(id), catalog, new StartOptions { NewRules = true }), Nav(id), catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        state.Sectors ??= SectorMap.For(Def(id));
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        CommandTree tree = state.Command;
        tree.Sync(state);
        CommandNode post = null;
        if (career is CommandLevel level)
        {
            state.Mode = CampaignMode.Career;
            tree.Sync(state);
            CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First(f => tree.SectorsOf(f).Any());
            post = level == CommandLevel.Fleet ? fleet : level == CommandLevel.Sector ? tree.SectorsOf(fleet).OrderBy(s => s.Id).First() : level == CommandLevel.Theatre ? tree.Root
                : tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId && t.Ships.Count > 1 && t.Convoy == null && state.IsPlayerSide(t.SideId)));
            state.CareerProgress.Rank = level == CommandLevel.Theatre ? 4 : level == CommandLevel.Fleet ? 3 : level == CommandLevel.Sector ? 2 : 0;
            Assert.True(Career.SetPlayerNode(state, post, tell: false) == null, "(his post)");
            Promotions.Tick(state, sim.Catalog);
        }
        foreach (CommandNode n in tree.Nodes.Where(n => n != post && n.Level is CommandLevel.Fleet or CommandLevel.Sector or CommandLevel.TaskForce).ToList())
            tree.Set(n, Automation.Automatic);
        tree.Sync(state);
        tree.Held.Clear();
        return sim;
    }

    private static void Ticks(ViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static AdmiraltyViewModel Open(CampaignSim sim, out Pictures pictures, Action<GeoPoint> center = null)
    {
        pictures = new Pictures();
        var model = new AdmiraltyViewModel(sim, pictures, t => { }, center ?? (g => { }));
        model.Tabs.Items[3].Command.Execute(null);
        Ticks(model, 2);
        return model;
    }

    private static HeldOperation Op(CampaignSim sim, CommandNode holder, int id, string name, OperationTemplate template, OrderKind kind, double hoursLeft, double progress = 0, int required = 24, int target = 0)
    {
        CampaignState state = sim.State;
        var phase = new AdmiraltyOrder
        {
            Id = id + 1, Kind = kind, Title = $"{name} phase 1: hold the line", SideId = state.PlayerSideId, Status = OrderStatus.Active, Phase = 1, Deadline = state.Now.AddHours(hoursLeft), DurationHours = 96,
            Area = North, AreaNm = 50, Required = required, Progress = progress, TargetId = target,
        };
        var held = new HeldOperation { HolderId = holder.Id, Operation = new AdmiraltyOperation { Id = id, Name = name, Template = template, SideId = state.PlayerSideId, Status = OrderStatus.Active } };
        held.Phases.Add(phase);
        state.Command.Held.Add(held);
        return held;
    }

    private static SituationRow Row(AdmiraltyViewModel model, CommandNode node) => model.SituationRows.SingleOrDefault(r => r.NodeId == node.Id && r.Key != "theatre");

    // Every cell of a line as text.
    private static string Print(SituationRow r) =>
        r.FleetVisibility == Visibility.Visible
            ? $"FLEET  {r.Name} [{r.Base}] | {r.Commander} | {r.StateWord}{r.StateTail} | DOING: {r.Doing} | OP: {(r.OpVisibility == Visibility.Visible ? $"{r.Code} [{r.Status}] {r.OpLine}" : "-")} | LAST: {(r.LastVisibility == Visibility.Visible ? $"{r.Tally} / {r.Latest}" : "-")}"
            : $"  SECTOR {r.Name} | {r.Commander} | {r.StateWord}{r.StateTail} | DOING: {r.Doing} | OP: {(r.OpVisibility == Visibility.Visible ? $"{r.Code} [{r.Status}] {r.OpLine}" : "-")} | LAST: {r.Latest}";

    private static IEnumerable<string> Cells(AdmiraltyViewModel model) =>
        model.SituationRows.SelectMany(r => new[] { r.Name, r.Commander, r.Doing, r.DoingFull, r.Code, r.OpLine, r.OpTip ?? "", r.Tally, r.Latest })
            .Concat(new[] { model.Situation.Doing, model.Situation.LastCount }).Concat(model.Situation.Groups.Select(g => g.Line)).Concat(model.Situation.Last.Select(l => l.Text));

    // ---- Who is listed ----

    public static void TheatreCommanderListsEveryFleetAndSectorOnAutomatic()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        AdmiraltyViewModel model = Open(sim, out _);
        Assert.True(model.SituationTab.TabVisibility == Visibility.Visible && model.SituationTab.Name == "Situation", "the fourth tab, Situation");
        List<CommandNode> fleets = tree.Fleets.OrderBy(f => f.Id).ToList();
        var expected = new List<int>();
        foreach (CommandNode f in fleets)
        {
            expected.Add(f.Id);
            expected.AddRange(tree.SectorsOf(f).OrderBy(s => s.Id).Select(s => s.Id));
        }
        Assert.True(model.SituationRows.Select(r => r.NodeId).SequenceEqual(expected), $"a line per fleet, its sectors under it ({model.SituationRows.Count} lines, {expected.Count} expected)");
        Assert.True(model.SituationRows.Where(r => fleets.Any(f => f.Id == r.NodeId)).All(r => r.FleetVisibility == Visibility.Visible && r.SectorVisibility == Visibility.Collapsed), "fleet lines");
        // (After the commander's name, the trait that sets his temper, as in "Capt Andrew Webb · Aggressive".)
        CommanderPerson bold = Commanders.PersonOf(state, tree.SectorsOf(fleets[0]).OrderBy(s => s.Id).Last());
        bold.Flaws.Clear();
        bold.Personality.Clear();
        bold.Personality.Add("aggressive");
        state.Now = state.Now.AddMinutes(11);
        Ticks(model, 1);
        foreach (SituationRow r in model.SituationRows)
            if (Commanders.PersonOf(state, tree.Node(r.NodeId)) is CommanderPerson p)
            {
                string trait = Admiralty.TemperTrait(p);
                string expectedWho = Commanders.Title(state, p) + (trait != null ? $" · {CommanderView.Line(Commanders.Book(state), trait).Name}" : "");
                Assert.True(r.Commander == expectedWho, $"{r.Name}: {r.Commander} (expected {expectedWho})");
            }
        Assert.True(Row(model, tree.SectorsOf(fleets[0]).OrderBy(s => s.Id).Last()).Commander == $"{Commanders.Title(state, bold)} · Aggressive", "an aggressive commander: \"<name> · Aggressive\"");
        // (A sector taken under his direct control: listed;a fleet taken with its sectors on Automatic: its line stays as their head.)
        CommandNode sector = tree.SectorsOf(fleets[0]).OrderBy(s => s.Id).First();
        tree.Set(sector, Automation.Manual);
        tree.Set(fleets[1], Automation.Manual);
        tree.Sync(state);
        Ticks(model, 1);
        // (Listed, in grey, "Under your direct control.")
        SituationRow direct = Row(model, sector);
        Assert.True(direct != null && direct.Doing == "Under your direct control." && direct.DoingBrush == AdmiraltyViewModel.DimText, $"a sector under his direct control ({direct?.Doing})");
        SituationRow head = Row(model, fleets[1]);
        Assert.True(head != null && head.Doing == "Under your direct control." && head.DoingBrush == AdmiraltyViewModel.DimText, $"a fleet he runs, as its sectors' head ({head?.Doing})");
        NothingLogged("Theatre Commander");
    }

    public static void CareerPutsHisOwnPostFirst()
    {
        // (A fleet post: his fleet first, its line YOU in grey, no LAST 3 DAYS; his delegated sectors under it.)
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        CommandTree tree = sim.State.Command;
        CommandNode own = tree.PlayerNode;
        AdmiraltyViewModel model = Open(sim, out _);
        SituationRow first = model.SituationRows[0];
        Assert.True(first.NodeId == own.Id && first.StateWord == "YOU" && first.Doing == "Your own fleet. The sectors you have delegated report below." && first.LastVisibility == Visibility.Collapsed
                    && first.DoingBrush == AdmiraltyViewModel.DimText, $"his fleet first ({first.Name}: {first.Doing})");
        Assert.True(model.SituationRows.Skip(1).TakeWhile(r => r.SectorVisibility == Visibility.Visible).Select(r => r.NodeId).SequenceEqual(tree.SectorsOf(own).OrderBy(s => s.Id).Select(s => s.Id)),
            "his delegated sectors under it");
        Assert.True(model.SituationRows.Count(r => r.FleetVisibility == Visibility.Visible) == tree.Fleets.Count(), "every fleet, Career as Theatre Commander");
        CommandNode mine = tree.SectorsOf(own).OrderBy(s => s.Id).First();
        tree.Set(mine, Automation.Manual);
        tree.Sync(sim.State);
        Ticks(model, 1);
        Assert.True(Row(model, mine)?.Doing == "Under your direct control." && Row(model, mine).DoingBrush == AdmiraltyViewModel.DimText, "one of his sectors he runs himself: in grey");

        NothingLogged("Career");
    }

    // ((1.0.5, C3: every post) The tab at every post: the line of his post, or the one that holds it, first; its
    // operations at every post; nothing reads "Your own fleet" but at a fleet post.)
    public static void EveryPostSeesTheTab()
    {
        foreach (CommandLevel? level in new CommandLevel?[] { CommandLevel.TaskForce, CommandLevel.Sector, CommandLevel.Fleet, CommandLevel.Theatre, null })
        {
            CampaignSim sim = NewSim(level);
            CampaignState state = sim.State;
            CommandTree tree = state.Command;
            CommandNode post = tree.PlayerNode;
            List<CommandNode> fleets = tree.Fleets.OrderBy(f => f.Id).ToList();
            CommandNode other = fleets.Last(f => post == null || f != post && f != tree.FleetOf(post));
            Op(sim, other, 900, "KESTREL", OperationTemplate.SeaControl, OrderKind.Barrier, 48);
            AdmiraltyViewModel model = Open(sim, out _);
            string at = level?.ToString() ?? "Theatre Commander";
            Assert.True(model.SituationTab.TabVisibility == Visibility.Visible && model.SituationTab.On && model.SituationTab.Count == "1 operation", $"{at}: the tab and its note ({model.SituationTab.Count})");
            Assert.True(Row(model, other).Code == "Operation KESTREL", $"{at}: another fleet's operation shown");
            List<SituationRow> rows = model.SituationRows.ToList();
            bool fleetPost = level == CommandLevel.Fleet;
            Assert.True(rows.Count(r => r.Doing == "Your own fleet. The sectors you have delegated report below.") == (fleetPost ? 1 : 0), $"{at}: \"Your own fleet\" only at a fleet post");
            Assert.True(rows.Count(r => r.Doing == "Your own sector.") == (level == CommandLevel.Sector ? 1 : 0), $"{at}: \"Your own sector.\" only at a sector post");
            if (level is CommandLevel.TaskForce or CommandLevel.Sector or CommandLevel.Fleet)
            {
                CommandNode hisFleet = post.Level == CommandLevel.Fleet ? post : tree.FleetOf(post);
                Assert.True(rows[0].NodeId == hisFleet.Id, $"{at}: the fleet that holds his post first ({rows[0].Name})");
            }
            if (level == CommandLevel.TaskForce)
            {
                TaskForce his = state.TaskForces.First(t => t.Id == post.MoverId);
                Assert.True(tree.SectorOf(post) != null, $"(his group in a sector: {his.Name})");
                SituationRow sector = Row(model, tree.SectorOf(post));
                Assert.True(sector.Doing.Contains($"{his.Name}: your own group.") && rows[0].StateWord != "YOU", $"{at}: his group in his sector's line ({sector.Doing}; fleet {rows[0].StateWord})");
                Console.WriteLine($"    CAPTAIN: {Print(rows[0])}");
                Console.WriteLine($"    CAPTAIN: {Print(sector)}");
            }
            if (level == CommandLevel.Sector)
                Assert.True(Row(model, post).StateWord == "YOU" && Row(model, post).DoingBrush == AdmiraltyViewModel.DimText, $"{at}: his sector marked");
            if (level == CommandLevel.Theatre || level == null)
                Assert.True(rows.Where(r => r.FleetVisibility == Visibility.Visible && r.Key != "theatre").Select(r => r.NodeId).SequenceEqual(fleets.Select(f => f.Id)), $"{at}: the fleets in order");
            NothingLogged(at);
        }
    }

    // ---- The operation column: the old band's rows ----

    public static void TheOperationColumnIsTheOldBand()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        List<CommandNode> fleets = tree.Fleets.OrderBy(f => f.Id).ToList();
        AdmiraltyViewModel model = Open(sim, out Pictures pictures);
        Assert.True(model.SituationTab.Count == "" && model.Header[1].Value == "none", $"none yet ({model.SituationTab.Count}, {model.Header[1].Value})");
        Op(sim, fleets[0], 100, "ANVIL", OperationTemplate.Amphibious, OrderKind.CapturePort, 240);
        Op(sim, fleets[1], 200, "STEEL NET", OperationTemplate.SeaControl, OrderKind.Barrier, 9, 0, 24);
        TaskForce enemy = state.TaskForces.First(t => !state.IsPlayerSide(t.SideId) && t.Ships.Count > 0);
        CommandNode sector = tree.SectorsOf(fleets[2]).OrderBy(s => s.Id).First();
        Op(sim, sector, 300, "SEA LANCE", OperationTemplate.FleetAction, OrderKind.FleetAction, 72, 0, 2, enemy.Id);
        Assert.True(state.Definition.fogOfWar, "(the fog on)");
        state.IntelOf(state.PlayerSideId).Contacts.Remove(enemy.Id);
        state.Now = state.Now.AddMinutes(11);
        Ticks(model, 1);
        List<OtherOperation> band = sim.Admiralty.OtherOperations();
        Assert.True(band.Count == 3 && model.SituationTab.Count == "3 operations", $"the tab's note ({model.SituationTab.Count})");
        foreach (OtherOperation o in band)
        {
            SituationRow row = Row(model, o.Holder);
            Assert.True(row != null && row.OpVisibility == Visibility.Visible && row.Code == o.Code && row.Status == o.Status && row.OpLine.StartsWith($"{o.Type} · phase 1 of 1 · ")
                        && row.OpLine.EndsWith(" left") && row.OpTip.Contains(o.PhaseLine) && row.OpTip.Contains(o.Doing) && row.OpTip.Contains(o.Target) && row.OpTip.Contains(o.DeadlineFull),
                $"{o.Code}: {row?.Code} [{row?.Status}] {row?.OpLine} / {row?.OpTip}");
        }
        SituationRow steel = Row(model, fleets[1]), lance = Row(model, sector);
        Assert.True(steel.OpLine == "Sea control · phase 1 of 1 · 8 h 49 min left" && steel.Status == "BEHIND" && steel.StatusBrush == AdmiraltyViewModel.WarnText, steel.OpLine);
        Assert.True(Row(model, fleets[0]).OpLine.EndsWith("days left") && Row(model, fleets[0]).StatusBrush == AdmiraltyViewModel.Good, Row(model, fleets[0]).OpLine);
        Assert.True(lance.DoingSpan == 1 && lance.Code == "Operation SEA LANCE" && Row(model, tree.SectorsOf(fleets[2]).OrderBy(s => s.Id).Last()).DoingSpan == 3, "a sector's own operation in its column");
        // (Fog: the unheld enemy of the fleet action is never named.)
        Assert.True(!Cells(model).Any(c => c.Contains(enemy.Name)) && lance.OpTip.Contains("The enemy's main force"), $"unheld: {lance.OpTip}");
        Assert.True(model.Header[1].Value == "3 under way" && model.Header[1].Sub == "1 behind" && model.Header[1].Warn, $"{model.Header[1].Value} / {model.Header[1].Sub}");
        // (The war plan's: a "Theatre command" line after the fleets.)
        Op(sim, tree.Root, 400, "GRANITE", OperationTemplate.SeaControl, OrderKind.Barrier, 48);
        Ticks(model, 1);
        Assert.True(model.SituationRows.Last().Key == "theatre" && model.SituationRows.Last().Name == "Theatre command" && model.SituationRows.Last().Code == "Operation GRANITE", "the war plan's last");
        // (Its progress live; idle ticks build nothing and make nothing.)
        tree.Held.First(h => h.Operation.Name == "STEEL NET").Phase.Progress = 6;
        Ticks(model, 1);
        Assert.True(Row(model, fleets[1]).OpTip.Contains("6 of 24 h held"), Row(model, fleets[1]).OpTip);
        Ticks(model, 2);
        int builds = model.Builds, lookups = pictures.Lookups;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds && bytes == 0 && pictures.Lookups == lookups, $"idle: {model.Builds - builds} builds ({model.LastBuilt}), {bytes} bytes, {pictures.Lookups - lookups} lookups");
        NothingLogged("the operation column");
    }

    // ---- LAST 3 DAYS, the card, Show on map, the figures ----

    public static void SuccessesTheCardAndShowOnMap()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First(f => tree.SectorsOf(f).Count() > 1);
        List<CommandNode> sectors = tree.SectorsOf(fleet).OrderBy(s => s.Id).ToList();
        GeoPoint? centred = null;
        AdmiraltyViewModel model = Open(sim, out _, g => centred = g);
        Assert.True(Row(model, fleet).Tally == "nothing yet" && Row(model, fleet).TallyBrush == AdmiraltyViewModel.DimText && Row(model, sectors[0]).Latest == "", "nothing yet");
        DateTime start = state.Now;
        AlliedSuccesses.Record(state, fleet, sectors[0], SuccessKind.Raid, "the raid on Maizuru met, 4 raiders shot down.", North, downed: 4);
        state.Now = start.AddHours(1);
        AlliedSuccesses.Record(state, fleet, sectors[1], SuccessKind.Sea, "DESRON 15 engaged a reported contact, 2 ships sunk, for the loss of 1 of ours.", North, sunk: 2, damaged: 1, lost: 1);
        AlliedSuccesses.Lost(state, fleet, sectors[1], 1);
        state.Now = start.AddHours(2);
        AlliedSuccesses.Record(state, fleet, null, SuccessKind.Phase, "Operation ANVIL, phase 1 of 2 done: blockade Subic Bay.", North);
        state.Now = start.AddHours(3);
        AlliedSuccesses.Record(state, fleet, sectors[0], SuccessKind.Lane, "a submarine sunk on the Yokosuka–Guam lane by Escort Flotilla 3.", North, sunk: 1);
        Ticks(model, 1);
        SituationRow f = Row(model, fleet), s0 = Row(model, sectors[0]), s1 = Row(model, sectors[1]);
        string clock = TimeText.At(state.Now, state.Now);
        Assert.True(f.Tally == "3 sunk, 1 damaged · 1 lost" &&f.Latest == $"{clock} · A submarine sunk on the Yokosuka–Guam lane by Escort Flotilla 3", $"the fleet: {f.Tally} / {f.Latest}");
        Assert.True(s0.Latest == $"{clock} · A submarine sunk on the Yokosuka–Guam lane by Escort Flotilla 3" && s1.Latest.EndsWith("· DESRON 15 engaged a reported contact, 2 ships sunk, for the loss of 1 of ours"),
            $"the sectors: {s0.Latest} / {s1.Latest}");
        Assert.True(model.Header[2].Value == "4 successes" && model.Header[2].Sub == "3 ships sunk", $"{model.Header[2].Value} / {model.Header[2].Sub}");

        // (The card: the Command tab's head, the last three newest first, his groups; Show on map at the fleet's base.)
        Assert.True(model.Situation.Visibility == Visibility.Collapsed && model.NoSituationVisibility == Visibility.Visible, "no card before a click");
        f.SelectCommand.Execute(null);
        SituationCard card = model.Situation;
        Assert.True(f.Selected && !s0.Selected && card.Visibility == Visibility.Visible && card.Head.Label == "FLEET COMMANDER" && card.Head.Name == Commanders.Title(state, Commanders.PersonOf(state, fleet)),
            $"his card ({card.Head.Label} {card.Head.Name})");
        Assert.True(card.Last.Count == 3 && card.Last[0].Text == "A submarine sunk on the Yokosuka–Guam lane by Escort Flotilla 3." && card.Last[2].Text.StartsWith("DESRON 15")
                    && card.LastCount == "3 sunk, 1 damaged · 1 lost",$"the last three ({string.Join(" | ", card.Last.Select(l => l.Text))})");
        int groups = tree.Nodes.Count(n => n.Level == CommandLevel.TaskForce && tree.FleetOf(n) == fleet && state.TaskForces.Any(t => t.Id == n.MoverId && t.Convoy == null));
        Assert.True(card.Groups.Count == groups && card.GroupsCount.StartsWith($"{groups} task force") && card.Doing == f.DoingFull, $"his groups ({card.GroupsCount})");
        card.ShowCommand.Execute(null);
        BaseDefinition home = AdmiraltyViewModel.FleetBaseOf(state, state.Definition.Fleet(fleet.FleetId));
        Assert.True(home != null && centred is GeoPoint at && at.Equals(state.Position(home)), $"Show on map: the fleet's base ({home?.name})");
        s0.SelectCommand.Execute(null);
        Assert.True(s0.Selected && !f.Selected && card.Head.Label == "SECTOR COMMANDER" && card.Last.Count == 2 && card.ShowVisibility == Visibility.Visible, "a sector's card");
        card.ShowCommand.Execute(null);
        Assert.True(centred is GeoPoint mid && mid.Equals(state.Sectors.Labels[state.Sectors.Index(sectors[0].SectorId)]), "Show on map: the sector's middle");
        s0.SelectCommand.Execute(null);
        Assert.True(s0.Selected, "a second click leaves it selected");
        // (AT SEA: the groups of the commanders listed at sea, of all theirs.)
        int all = 0, sea = 0;
        foreach (CommandNode n in tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.Automatic(n) && tree.FleetOf(n) != null))
            if (state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId && t.Convoy == null) is TaskForce t)
            {
                all++;
                sea += t.AtSea ? 1 : 0;
            }
        Assert.True(model.Header[0].Key.Length > 0 && model.Header[0].Value == $"{sea} of {all}" && model.Header[0].Sub == "task forces", $"AT SEA {model.Header[0].Value} ({sea} of {all})");
        Assert.True(model.Header.Context == "What the commands you do not run yourself are doing, and why", model.Header.Context);
        NothingLogged("successes and the card");
    }

    // ---- "Doing now, and why": the commanders' sentences ----

    public static void TheLinesSayTheCommandersOwnSentences()
    {
        CampaignSim sim = NewSim();
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First(f => tree.SectorsOf(f).Any(s => tree.Nodes.Any(n => n.Level == CommandLevel.TaskForce && tree.SectorOf(n) == s)));
        CommandNode sector = tree.SectorsOf(fleet).First(s => tree.Nodes.Any(n => n.Level == CommandLevel.TaskForce && tree.SectorOf(n) == s && state.TaskForces.Any(t => t.Id == n.MoverId && t.Convoy == null)));
        CommandNode node = tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && tree.SectorOf(n) == sector && state.TaskForces.Any(t => t.Id == n.MoverId && t.Convoy == null));
        TaskForce group = state.TaskForces.First(t => t.Id == node.MoverId);
        node.Doing = $"ordered by {sector.Commander} (Capt Andrew Webb) to patrol the approaches to Sasebo";
        fleet.Doing = "moved Escort Flotilla 2 to East China Sea";
        state.NoLandingGroupTold.Clear();
        BaseDefinition lost = state.Definition.bases.FirstOrDefault(b => tree.FleetOf(tree.SectorAt(state, state.Position(b))) == fleet && state.IsPlayerSide(state.OwnerOf(b.id)));
        AdmiraltyViewModel model = Open(sim, out _);
        SituationRow s = Row(model, sector), f = Row(model, fleet);
        Assert.True(s.Doing.Contains($"{group.Name}: patrol the approaches to Sasebo.") && !s.Doing.Contains("ordered by"), $"its group's sentence, its own order's words left out: {s.Doing}");
        List<TaskForce> his = tree.Nodes.Where(n => n.Level == CommandLevel.TaskForce && tree.FleetOf(n) == fleet).Select(n => state.TaskForces.FirstOrDefault(t => t.Id == n.MoverId && t.Convoy == null))
            .Where(t => t != null).ToList();
        string running = $"Running its sectors: {his.Count(t => t.AtSea)} of {his.Count} task forces at sea. Latest: moved Escort Flotilla 2 to East China Sea.";
        Assert.True(f.Doing == running, $"{f.Doing} (expected {running})");
        // (C2's "no landing group" on its fleet's line, for a lost base of the side's in its waters.)
        if (lost != null)
        {
            string red = state.Definition.bases.Select(b => state.OwnerOf(b.id)).First(o => o != null && !state.IsPlayerSide(o));
            state.SetOwner(lost.id, red);
            state.NoLandingGroupTold.Add(lost.id);
            state.Now = state.Now.AddMinutes(11);
            Ticks(model, 1);
            f = Row(model, fleet);
            Console.WriteLine($"    FLEET LINE: {f.Doing}");
            Assert.True(!Invasions.WasOurs(lost, state.PlayerSideId) || f.Doing.EndsWith($"No landing group to retake {lost.name}."), f.Doing);
        }
        // (A sector with no groups: grey.)
        SituationRow empty = model.SituationRows.FirstOrDefault(r => r.SectorVisibility == Visibility.Visible && r.Doing == "No task force under its command.");
        Assert.True(empty == null || empty.DoingBrush == AdmiraltyViewModel.DimText, "an empty sector in grey");
        NothingLogged("the sentences");
    }

    // ---- The old band gone ----

    public static void TheOldBandIsGoneFromTheCommandTab()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("AdmiraltyWindow.xaml"), Read);
        Assert.True(!xaml.Contains("OtherOpsBand") && !xaml.Contains("Other commands’ operations") && !xaml.Contains("include: OtherOperationsBand") && xaml.Contains("SituationRows"), "the band's XAML gone, the tab's in");
        Assert.True(typeof(AdmiraltyViewModel).GetProperty("Others") == null && Read("OtherOperationsBand.xaml") == null, "its view model gone");
    }

    // ---- The layout, with the longest real texts ----

    public static void TheTabLaysOutWithTheLongestTexts()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("AdmiraltyWindow.xaml"), Read);
        string[] ids = { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "atlantic_1972_red_storm_rising" };
        string longestFleet = ids.SelectMany(i => Def(i).fleets.Select(x => x.name)).OrderByDescending(n => n.Length).First();
        string longestSector = ids.SelectMany(i => Def(i).sectors.Select(x => x.name)).OrderByDescending(n => n.Length).First();
        string longestBase = ids.SelectMany(i => Def(i).bases.Select(x => x.name)).OrderByDescending(n => n.Length).First();
        string[] words = (string[])typeof(Admiralty).GetField("BlueNames", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
        string longestOp = $"Operation {words.OrderByDescending(w => w.Length).First()}";
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        CampaignState state = sim.State;
        string longestWho = Commanders.StaffOf(state).People.Select(p => Commanders.Title(state, p)).OrderByDescending(n => n.Length).First();
        string longestSuccess = $"{longestOp}, phase 2 of 3 done: hold the area off {longestBase}.";
        string longestFight = $"the landing force off {longestBase} turned back, 2 landing ships sunk, 1 damaged, 3 aircraft shot down, for the loss of 3 of ours.";
        Console.WriteLine($"    LONGEST: fleet \"{longestFleet}\", sector \"{longestSector}\", base \"{longestBase}\", operation \"{longestOp}\", commander \"{longestWho}\"");
        Console.WriteLine($"    LONGEST: success \"{longestSuccess}\" / \"{longestFight}\"");
        CommandTree tree = state.Command;
        List<CommandNode> fleets = tree.Fleets.OrderBy(f => f.Id).ToList();
        Op(sim, fleets[1], 100, "NORTHERN WEDGE", OperationTemplate.Amphibious, OrderKind.CapturePort, 240);
        AdmiraltyViewModel model = Open(sim, out _);
        // (Selected first: a click refreshes the rows.)
        model.SituationRows.Skip(1).First(r => r.FleetVisibility == Visibility.Visible).SelectCommand.Execute(null);
        foreach (SituationRow r in model.SituationRows)
        {
            r.Name = r.FleetVisibility == Visibility.Visible ? longestFleet : longestSector;
            r.Commander = $"{longestWho} (you)";
            r.Base = longestBase.Length > 14 ? longestBase.Substring(0, 14) : longestBase;
            r.Doing = $"{longestSuccess} {longestFight} {longestSuccess}";
            r.Tally = "12 ships sunk, 12 lost";
            r.Latest = $"8 Jun · {longestFight}";
            if (r.OpVisibility == Visibility.Visible)
            {
                r.Code = longestOp;
                r.OpLine = "Retake a port · phase 2 of 3 · 9.5 days left";
            }
        }
        model.Situation.Doing =$"{longestSuccess} {longestFight}";
        foreach (var (width, height) in Layout.WindowSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Layout.Settle(view, root, ref time);
            string where = $"the Situation tab at {width} x {height}";
            Layout.Check(root, where);
            // (Which texts give way: each trimmed one, by its first words.)
            double Natural(TextBlock t)
            {
                var probe = new TextBlock { Text = t.Text, FontSize = t.FontSize, FontWeight = t.FontWeight };
                probe.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
                return probe.DesiredSize.Width;
            }
            var trimmed = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text) && t.TextTrimming != TextTrimming.None
                                                                                   && t.TextWrapping == TextWrapping.NoWrap && Natural(t) > t.ActualWidth + 0.5)
                .Select(t => $"\"{(t.Text.Length > 22 ? t.Text.Substring(0, 22) : t.Text)}\" {Natural(t):0}>{t.ActualWidth:0}").Distinct().Take(14);
            // (The fleets' two-line doing: its height, at most two lines.)
            var twoLines = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t) && t.TextWrapping == TextWrapping.Wrap && t.MaxHeight == 34).Select(t => t.ActualHeight).Distinct();
            Console.WriteLine($"    {where}: the fleets' doing {string.Join("/", twoLines.Select(h => $"{h:0}"))} high");
            Console.WriteLine($"    {where}: ellipsised: {string.Join("; ", trimmed)}");
            // (The heads over their columns whatever the scroll bar; the fleet's and the operation's names, how much they get.)
            List<TextBlock> shown = Layout.Descendants(root).OfType<TextBlock>().Where(t => Layout.Shown(t)).ToList();
            var list0 = (FrameworkElement)root.FindName("SituationList");
            List<TextBlock> inList = Layout.Descendants(list0).OfType<TextBlock>().Where(t => Layout.Shown(t)).ToList();
            TextBlock opHead = inList.First(t => t.Text == "OPERATION"), opName = inList.First(t => t.Text == longestOp), lastHead = inList.First(t => t.Text == "LAST 3 DAYS"),
                tally = inList.First(t => t.Text == "12 ships sunk, 12 lost"), fleetName = inList.First(t => t.Text == longestFleet);
            double opOff = opName.PointToScreen(new Point(0, 0)).X - opHead.PointToScreen(new Point(0, 0)).X, lastOff = tally.PointToScreen(new Point(0, 0)).X - lastHead.PointToScreen(new Point(0, 0)).X;
            // (And every line's grid as wide as its place: a line wider than the list would be cut at its right edge, unseen by the text checks.)
            var headGrid = (Grid)VisualTreeHelper.GetParent(opHead);
            List<Grid> rowGrids = Layout.Descendants(list0).OfType<Grid>().Where(g => g != headGrid && g.ColumnDefinitions.Count == 9 && Layout.Shown(g)).ToList();
            Assert.True(rowGrids.Count > 5 && rowGrids.All(g => Math.Abs(g.ActualWidth - headGrid.ActualWidth) < 0.5), $"{where}: every line as wide as the heads ({string.Join(",", rowGrids.Select(g => $"{g.ActualWidth:0}").Distinct())} / {headGrid.ActualWidth:0})");
            Assert.True(Math.Abs(opOff) < 0.5 && Math.Abs(lastOff) < 0.5, $"{where}: the heads over their columns (OPERATION {opOff:0.0}, LAST 3 DAYS {lastOff:0.0})");
            Console.WriteLine($"    {where}: fleet name \"{longestFleet}\" {fleetName.ActualWidth:0} of {Natural(fleetName):0}; operation \"{longestOp}\" {opName.ActualWidth:0} of {Natural(opName):0}");
            var list = (FrameworkElement)root.FindName("SituationList");
            Assert.True(list != null && list.ActualWidth > 600, $"{where}: the list stands ({list?.ActualWidth})");
            Console.WriteLine($"    {where}: the list {list.ActualWidth:0} wide");
        }
        NothingLogged("the layout");
    }

    // ---- A real campaign, two days on: its rows printed ----

    public static void ARealCampaignTwoDaysOnPrinted()
    {
        // (A captain's post first, then a fleet post, then Theatre Commander.)
        foreach (CommandLevel? level in new CommandLevel?[] { CommandLevel.TaskForce, CommandLevel.Fleet, null })
        {
            bool career = level != null;
            CampaignSim sim = NewSim(level);
            CampaignState state = sim.State;
            state.Definition.fogOfWar = true;
            state.NextOperation = state.Now;
            foreach (CommandNode fleet in state.Command.Fleets)
                fleet.NextOperation = state.Now;
            DateTime until = state.Now.AddDays(2);
            while (state.Now < until)
            {
                sim.Advance(state.Now.AddMinutes(30));
                if (state.PendingEngagement is Engagement met)
                {
                    if (!(CommandBattles.Commanders(state, met) && CommandBattles.Settle(sim, met) != null))
                        TestWorld.Pass(sim);
                }
            }
            AdmiraltyViewModel model = Open(sim, out _);
            Console.WriteLine($"    ==== East Asia 1985, {(career ? $"Career, post {state.Command.PlayerNode.Commander}" : "Theatre Commander")}, {state.Now:d MMM HH:mm}Z ====");
            Console.WriteLine($"    TAB: Situation {model.SituationTab.Count} | {model.Header.Context}");
            for (int i = 0; i < 3; i++)
                Console.WriteLine($"    {model.Header[i].Key.ToUpperInvariant()}: {model.Header[i].Value} ({model.Header[i].Sub})");
            foreach (SituationRow r in model.SituationRows)
                Console.WriteLine($"    {Print(r)}");
            SituationRow pick = model.SituationRows.Where(r => r.FleetVisibility == Visibility.Visible && r.StateWord != "YOU").OrderByDescending(r => r.Latest.Length).First();
            pick.SelectCommand.Execute(null);
            SituationCard card = model.Situation;
            Console.WriteLine($"    CARD: {card.Head.Label} | {card.Head.Name} | {card.Head.PostLine} | {card.Head.ReportsTo} | {card.StateWord}{card.StateTail}");
            Console.WriteLine($"    CARD DOING NOW, AND WHY: {card.Doing}");
            Console.WriteLine($"    CARD HIS GROUPS ({card.GroupsCount}): {string.Join(" | ", card.Groups.Select(g => $"{g.Name}: {g.Line}"))}");
            Console.WriteLine($"    CARD LAST 3 DAYS ({card.LastCount}): {string.Join(" | ", card.Last.Select(l => $"{l.When} {l.Text}"))}");
            // (The fog: no enemy group his side does not hold, or holds without knowing who it is, named in a doing or operation cell. A success
            // is stored as his side knew the enemy when it happened (C2, rule A1): named then only if identified then.)
            var contacts = state.IntelOf(state.PlayerSideId).Contacts;
            List<string> unknown = state.TaskForces.Where(t => !state.IsPlayerSide(t.SideId) && !(contacts.TryGetValue(t.Id, out Contact c) && c.Identified)).Select(t => t.Name).Distinct().ToList();
            List<string> live = model.SituationRows.SelectMany(r => new[] { r.Doing, r.DoingFull, r.Code, r.OpLine, r.OpTip ?? "" }).Concat(new[] { card.Doing }).Concat(card.Groups.Select(g => g.Line)).ToList();
            List<string> leaks = live.Where(cell => cell != null && unknown.Any(n => cell.Contains(n))).ToList();
            Assert.True(leaks.Count == 0, $"no unheld enemy named: {string.Join(" | ", leaks.Take(3))}");
            // (No job key ("guard:kure:1") and no strength figures in a doing text.)
            List<string> keys = live.Where(cell => cell != null && (System.Text.RegularExpressions.Regex.IsMatch(cell, @"\b[a-z]+:[a-z0-9]") || cell.Contains(" against its "))).ToList();
            Assert.True(keys.Count == 0, $"no job key or figures: {string.Join(" | ", keys.Take(3))}");
            Assert.True(level == CommandLevel.Fleet ? model.SituationRows[0].StateWord == "YOU"
                : level == CommandLevel.TaskForce ? model.SituationRows[0].NodeId == state.Command.FleetOf(state.Command.PlayerNode)?.Id
                : model.SituationRows.All(r => r.StateWord != "YOU"), "his own post, or the fleet that holds it, first");
        }
    }
}
