using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// (Rework G9-5) Hand to commander on the ADMIRALTY window's Orders tab, over the
// real East Asia 1985 campaign: HAND TO COMMANDER on an operation under way, the picker in the chart's place (open, live refresh, greyed rows, choosing, cancel, reopen), confirm naming the
// commander, handed down (HANDED DOWN under way, CARRIED OUT BY, TAKE BACK in place of More time and Hand to commander, Call off at the same cost), take back; idle ticks make and rebuild
// nothing; the window laid out in both states at its real bounds; nothing logged.
internal static class AdmiraltyHandDownTests
{
    private sealed class Pictures : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups, Charts;
        public readonly List<string> Alerts = new List<string>();

        public ImageSource Portrait(string file)
        {
            Lookups++;
            return file == null ? null : _image;
        }

        public ImageSource PlayerPortrait(CampaignState state) => null;

        public ImageSource Insignia(string path)
        {
            Lookups++;
            return path == null ? null : _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            return nation == null ? null : _image;
        }

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return unitIni == null ? null : _image;
        }

        public ImageSource Chart(byte[] mask, int width, int height)
        {
            Charts++;
            return _image;
        }

        public void Alert(string message) => Alerts.Add(message);
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(CommandLevel? career = null)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        if (career != null)
        {
            state.Mode = CampaignMode.Career;
            state.Command.Sync(state);
        }
        for (int guard = 0; guard < 8; guard++)
        {
            if (state.PendingEngagement != null)
                TestWorld.Pass(sim);
            sim.Advance(state.Now.AddMinutes(4));
        }
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        if (career is CommandLevel at)
        {
            CommandTree tree = state.Command;
            CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First(f => state.TaskForces.Any(t => t.Ships.Count > 0 && tree.FleetOf(tree.NodeOf(t.Id)) == f));
            CommandNode post = at == CommandLevel.Fleet ? fleet : tree.SectorsOf(fleet).OrderBy(s => s.Id).First();
            state.CareerProgress.Rank = at == CommandLevel.Fleet ? 3 : 2;
            Assert.True(Career.SetPlayerNode(state, post, tell: false) == null, "(his post)");
            // ((Rework P9, D) What came into his post carries on with its commanders (Career.CarryOn); these tests start from a post wholly
            // his, as before D: each carried-on node taken back to his direct control, as Manual's way back does.)
            foreach (CommandNode carried in tree.Nodes.Where(n => n.CarriedOn).ToList())
                tree.Set(carried, Automation.Inherit);
            tree.Sync(state);
            Promotions.Tick(state, sim.Catalog);
        }
        return sim;
    }

    private static void Ticks(AdmiraltyViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Idle(AdmiraltyViewModel model, Pictures pictures, string when)
    {
        Ticks(model, 2);
        int builds = model.Builds, lookups = pictures.Lookups, charts = pictures.Charts;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} parts (the {model.LastBuilt})");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups && pictures.Charts == charts, $"{when}: idle ticks looked up {pictures.Lookups - lookups} pictures");
    }

    // An operation accepted and its card selected.
    private static AdmiraltyOperation Accepted(CampaignSim sim, AdmiraltyViewModel model)
    {
        AdmiraltyOperation operation = sim.Admiralty.OfferOperation(sim.State.PlayerSideId);
        Assert.True(operation != null, "(an operation offered)");
        Assert.True(sim.Admiralty.Accept(operation) == null && operation.Status == OrderStatus.Active, "(accepted)");
        Ticks(model, 1);
        model.UnderWay.Single(c => c.Operation == operation).SelectCommand.Execute(null);
        return operation;
    }

    private static void Free(CampaignSim sim, CommandNode node)
    {
        sim.State.Command.Set(node, Automation.Automatic);
        sim.State.Command.Sync(sim.State);
    }

    // Theatre Commander: every state of the new action, in order.
    public static void TheTheatreCommanderHandsItDownAndTakesItBack()
    {
        CampaignSim sim = NewSim();
        var pictures = new Pictures();
        var model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
        Ticks(model, 2);
        CommandTree tree = sim.State.Command;
        List<CommandNode> fleets = tree.Fleets.OrderBy(f => f.Id).ToList();
        Free(sim, fleets[0]);
        AdmiraltyOperation operation = Accepted(sim, model);
        OrderBrief b = model.Brief;

        // (On its card: the usual buttons and the new one.)
        Assert.True(b.HandVisibility == Visibility.Visible && b.MoreTimeVisibility == Visibility.Visible && b.ChangesVisibility == Visibility.Visible, "HAND TO COMMANDER beside More time and Call off");
        Assert.True(b.TakeBackVisibility == Visibility.Collapsed && b.Carried.Visibility == Visibility.Collapsed && b.DiffVisibility == Visibility.Collapsed && !b.On, "not handed down");
        Assert.True(b.Picker.Visibility == Visibility.Collapsed && b.ChartRowVisibility == Visibility.Visible, "the chart in its place");
        Idle(model, pictures, "before the picker");

        // (Open.)
        b.HandCommand.Execute(null);
        HandPicker p = b.Picker;
        Assert.True(p.Visibility == Visibility.Visible && b.ChartRowVisibility == Visibility.Collapsed && b.On, "the picker in the chart's place, the button orange");
        Assert.True(p.Rows.Count == fleets.Count, $"its fleets ({p.Rows.Count})");
        Assert.True(p.Heading.StartsWith($"Operation {operation.Name} · from phase"), p.Heading);
        HandRow first = p.Rows[0];
        Assert.True(first.NodeId == fleets[0].Id && first.Selected && first.LiveVisibility == Visibility.Visible && first.OffVisibility == Visibility.Collapsed, "the free one first, chosen");
        Assert.True(first.Name.Length > 0 && first.Post.StartsWith(fleets[0].Commander) && first.Stance.Length > 0 && first.InTime.Contains(" of ") && first.Estimate.Length > 0, $"its line: {first.Name} / {first.Post} / {first.Stance} / {first.InTime} / {first.Estimate}");
        HandRow greyed = p.Rows[1];
        Assert.True(greyed.OffVisibility == Visibility.Visible && greyed.LiveVisibility == Visibility.Collapsed && greyed.Greyed == "Under your direct control", $"greyed: {greyed.Greyed}");
        Assert.True(p.ConfirmEnabled && p.ConfirmText.StartsWith("HAND TO ") && p.ConfirmText == p.ConfirmText.ToUpperInvariant(), p.ConfirmText);
        Assert.True(p.Answer.StartsWith(first.Name) && p.Answer.Contains("paid or penalised"), p.Answer);
        Assert.True(p.Facts.Select(f => f.Label).SequenceEqual(new[] { "IF DONE", "IF FAILED OR CALLED OFF", "TAKE BACK" }), string.Join(", ", p.Facts.Select(f => f.Label)));
        Assert.True(p.Facts[0].Value.Contains("renown") && p.Facts[1].Value.Contains($"−{operation.PenaltyRenown} renown") && p.Facts[2].Value.StartsWith("Free"), string.Join(" | ", p.Facts.Select(f => f.Value)));
        Idle(model, pictures, "the picker open");

        // (Live: a second fleet released comes alive; he is chosen.)
        Free(sim, fleets[1]);
        Ticks(model, 1);
        HandRow second = p.Rows.Single(r => r.NodeId == fleets[1].Id);
        Assert.True(second.LiveVisibility == Visibility.Visible && second.Greyed == "", "released: chooseable");
        string was = p.ConfirmText;
        second.SelectCommand.Execute(null);
        Assert.True(second.Selected && !first.Selected && p.Answer.StartsWith(second.Name), "chosen");
        Assert.True(p.ConfirmText.StartsWith("HAND TO ") && (p.ConfirmText != was || second.Name == first.Name), "confirm names him");

        // (Busy: greyed with the reason; the chosen one goes to the next.)
        tree.Held.Add(new HeldOperation { HolderId = fleets[1].Id, Operation = new AdmiraltyOperation { Id = 900, Name = "KESTREL" } });
        Ticks(model, 1);
        Assert.True(second.Greyed == "Running Operation KESTREL until it ends" && !second.Selected && p.Rows.Single(r => r.NodeId == fleets[0].Id).Selected, $"busy: {second.Greyed}");
        tree.Held.Clear();
        Ticks(model, 1);
        Idle(model, pictures, "after the live changes");

        // (Cancel, reopen.)
        p.CancelCommand.Execute(null);
        Assert.True(p.Visibility == Visibility.Collapsed && b.ChartRowVisibility == Visibility.Visible && !b.On && operation.HandedTo == 0, "cancelled: nothing changed");
        b.HandCommand.Execute(null);
        Assert.True(p.Visibility == Visibility.Visible && p.Rows.Count == fleets.Count, "reopened");
        // (Another card closes it; the same again.)
        b.HandCommand.Execute(null);
        Assert.True(p.Visibility == Visibility.Collapsed, "the button closes it too");
        b.HandCommand.Execute(null);

        // (Handed down.)
        int node = p.Rows.First(r => r.Selected).NodeId;
        p.ConfirmCommand.Execute(null);
        Assert.True(operation.HandedTo == node && p.Visibility == Visibility.Collapsed && b.ChartRowVisibility == Visibility.Visible && !b.On, "handed down, the picker gone");
        Assert.True(b.TakeBackVisibility == Visibility.Visible && b.MoreTimeVisibility == Visibility.Collapsed && b.HandVisibility == Visibility.Collapsed && b.ChangesVisibility == Visibility.Visible, "TAKE BACK in place of More time and Hand to commander, Call off still there");
        Assert.True(b.DiffVisibility == Visibility.Visible && b.Kind.Contains($"carried out by {tree.Node(node).Commander}"), b.Kind);
        CarriedBy c = b.Carried;
        Assert.True(c.Visibility == Visibility.Visible && c.Name == Commanders.Who(sim.State, tree.Node(node)) && c.Post.StartsWith(tree.Node(node).Commander) && c.Since.StartsWith("since ") && c.Stance.Length > 0 && c.Doing.Length > 0, $"carried by: {c.Name} / {c.Post} / {c.Since} / {c.Doing}");
        Assert.True(b.Facts.Select(f => f.Label).SequenceEqual(new[] { "DEADLINE", "REWARD", "IF FAILED" }), string.Join(", ", b.Facts.Select(f => f.Label)));
        Assert.True(b.Facts[2].Value.Contains("war will"), b.Facts[2].Value);
        OrderCard card = model.UnderWay.Single(x => x.Operation == operation);
        Assert.True(card.HandedVisibility == Visibility.Visible && card.Phase.Contains(tree.Node(node).Commander), card.Phase);
        Assert.True(model.Header[1].Sub == "1 handed down", model.Header[1].Sub);
        Idle(model, pictures, "handed down");

        // (Taken back.)
        b.TakeBackCommand.Execute(null);
        Assert.True(operation.HandedTo == 0 && operation.Status == OrderStatus.Active, "taken back");
        Assert.True(b.TakeBackVisibility == Visibility.Collapsed && b.Carried.Visibility == Visibility.Collapsed && b.MoreTimeVisibility == Visibility.Visible && b.HandVisibility == Visibility.Visible, "its usual buttons again");
        Assert.True(model.UnderWay.Single(x => x.Operation == operation).HandedVisibility == Visibility.Collapsed, "no tag");
        Idle(model, pictures, "taken back");

        // (Called off while handed down: at the same cost, no fault.)
        Assert.True(sim.Admiralty.HandDown(operation, node) == null, "(handed down again)");
        Ticks(model, 1);
        int renown = sim.State.RenownOf(sim.State.PlayerSideId);
        b.CallOffCommand.Execute(null);
        Ticks(model, 2);
        Assert.True(operation.Status == OrderStatus.Failed, $"called off ({operation.Status})");
        Assert.True(sim.State.RenownOf(sim.State.PlayerSideId) <= renown, "at the same cost");
        Assert.True(model.Header[1].Sub != "1 handed down", "off the count");
        Assert.True(pictures.Alerts.Count == 0, string.Join(" | ", pictures.Alerts));
        NothingLogged("handing down");
    }

    // The operation ended with the picker open: it goes, nothing thrown.
    public static void ThePickerGoesWithItsOperation()
    {
        CampaignSim sim = NewSim();
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        Free(sim, sim.State.Command.Fleets.OrderBy(f => f.Id).First());
        AdmiraltyOperation operation = Accepted(sim, model);
        model.Brief.HandCommand.Execute(null);
        Assert.True(model.Brief.Picker.Visibility == Visibility.Visible, "(open)");
        Assert.True(sim.Admiralty.CallOff(operation).Done, "(called off)");
        Ticks(model, 2);
        Assert.True(model.Brief.Picker.Visibility == Visibility.Collapsed && model.Brief.ChartRowVisibility == Visibility.Visible && !model.Brief.On, "the picker gone");
        NothingLogged("ended under the picker");
    }

    // A fleet post hands to a sector; a sector post has no such action; the planner taking the column closes the picker.
    public static void ThePickerFollowsThePost()
    {
        CampaignSim sim = NewSim(CommandLevel.Fleet);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model, 2);
        CommandTree tree = sim.State.Command;
        CommandNode post = tree.PlayerNode;
        List<CommandNode> sectors = tree.SectorsOf(post).OrderBy(s => s.Id).ToList();
        Free(sim, sectors[0]);
        AdmiraltyOperation operation = Accepted(sim, model);
        OrderBrief b = model.Brief;
        Assert.True(b.HandVisibility == Visibility.Visible, "a fleet post hands down");
        b.HandCommand.Execute(null);
        Assert.True(b.Picker.Rows.Count == sectors.Count && b.Picker.Rows[0].NodeId == sectors[0].Id, $"its sectors ({b.Picker.Rows.Count})");
        Assert.True(b.Picker.Facts[0].Value.Contains("promotion points"), b.Picker.Facts[0].Value);
        // (The planner: the picker gives way.)
        model.PlanSwitch.Command.Execute(null);
        Ticks(model, 1);
        Assert.True(b.Picker.Visibility == Visibility.Collapsed, "the planner takes the column");
        model.PlanSwitch.Command.Execute(null);
        b.HandCommand.Execute(null);
        b.Picker.ConfirmCommand.Execute(null);
        Assert.True(operation.HandedTo == sectors[0].Id && b.Carried.Post.StartsWith(sectors[0].Commander), "handed to the sector");

        CampaignSim below = NewSim(CommandLevel.Sector);
        var low = new AdmiraltyViewModel(below, new Pictures(), t => { }, g => { });
        Ticks(low, 2);
        AdmiraltyOperation own = below.Admiralty.OfferOperation(below.State.PlayerSideId);
        if (own != null && below.Admiralty.Accept(own) == null)
        {
            Ticks(low, 1);
            low.UnderWay.Single(c => c.Operation == own).SelectCommand.Execute(null);
            Assert.True(low.Brief.HandVisibility == Visibility.Collapsed && low.Brief.MoreTimeVisibility == Visibility.Visible, "nobody under a sector post");
        }
        NothingLogged("the posts");
    }

    // The window laid out with the picker open and handed down, at every width.
    public static void TheWindowLaysOutInBothStates()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("AdmiraltyWindow.xaml"), Read);
        foreach (string at in new[] { "picker", "handed" })
        {
            CampaignSim sim = NewSim();
            var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
            Ticks(model, 2);
            foreach (CommandNode fleet in sim.State.Command.Fleets.OrderBy(f => f.Id).Take(2))
                Free(sim, fleet);
            AdmiraltyOperation operation = Accepted(sim, model);
            model.Brief.HandCommand.Execute(null);
            if (at == "handed")
                model.Brief.Picker.ConfirmCommand.Execute(null);
            Assert.True(at == "picker" ? model.Brief.Picker.Visibility == Visibility.Visible : operation.HandedTo != 0, "(the state)");
            foreach (var (width, height) in Layout.WindowSizes)
            {
                var root = (FrameworkElement)GUI.ParseXaml(xaml);
                root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
                View view = GUI.CreateView(root);
                view.SetSize((int)width, (int)height);
                double time = 0;
                Layout.Settle(view, root, ref time);
                string where = $"hand to commander ({at}) at {width} x {height}";
                Layout.Check(root, where);
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                Assert.True(scrolls.Select(s => s.Name).OrderBy(n => n).SequenceEqual(new[] { "BodyScroll", "OrdersSideScroll" }), $"{where}: one scroll a column ({string.Join(", ", scrolls.Select(s => s.Name))})");
            }
        }
        NothingLogged("the layout");
    }
}
