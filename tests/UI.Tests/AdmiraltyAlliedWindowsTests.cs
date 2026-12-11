using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Details;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// (Rework G9-6 and G9-7) Other commands' operations on the Command tab and
// Ask for a group on the task force panel, over the real East Asia 1985 campaign: each state opened, refreshed live, left and come back to; idle ticks rebuilding and making nothing; the band laid
// out under the organigram at the window's real bounds; nothing logged.
internal static class AdmiraltyAlliedWindowsTests
{
    private sealed class Pictures : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;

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

        public ImageSource Flag(string nation) => null;
        public ImageSource Profile(string unitIni) => null;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);
    private static readonly GeoPoint North = new GeoPoint(39.5, 134.5);

    // Theatre Commander, or Career at a post of `level`; no operation of the staff's or the side AI's to get in the way.
    private static CampaignSim NewSim(CommandLevel? career = null)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        if (career is CommandLevel level)
        {
            state.Mode = CampaignMode.Career;
            state.Command.Sync(state);
            CommandTree tree = state.Command;
            CommandNode fleet = tree.Fleets.OrderBy(f => f.Id).First(f => tree.SectorsOf(f).Any());
            CommandNode post = level == CommandLevel.Fleet ? fleet : level == CommandLevel.Sector ? tree.SectorsOf(fleet).OrderBy(s => s.Id).First() : level == CommandLevel.Theatre ? tree.Root
                : tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId && t.Ships.Count > 1 && t.Convoy == null && state.IsPlayerSide(t.SideId)));
            state.CareerProgress.Rank = level == CommandLevel.Theatre ? 4 : level == CommandLevel.Fleet ? 3 : level == CommandLevel.Sector ? 2 : 0;
            Assert.True(Career.SetPlayerNode(state, post, tell: false) == null, "(his post)");
            Promotions.Tick(state, sim.Catalog);
        }
        state.Command.Held.Clear();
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

    private static void Idle(AdmiraltyViewModel model, Pictures pictures, string when)
    {
        Ticks(model, 2);
        int builds = model.Builds, lookups = pictures.Lookups;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} parts (the {model.LastBuilt})");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
        Assert.True(pictures.Lookups == lookups, $"{when}: idle ticks looked up {pictures.Lookups - lookups} pictures");
    }

    private static AdmiraltyViewModel Open(CampaignSim sim, out Pictures pictures)
    {
        pictures = new Pictures();
        var model = new AdmiraltyViewModel(sim, pictures, t => { }, g => { });
        model.Tabs.Items[1].Command.Execute(null);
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

    // ---- G9-7: the band moved into the Situation tab (1.0.5, C3): AdmiraltySituationTests ----

    // ---- G9-6 ----

    private static TaskForce OwnGroup(CampaignSim sim)
    {
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.First(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t));
        if (!group.AtSea)
            sim.Orders.Sortie(group);
        group.PortId = null;
        group.Route.Clear();
        group.LeavingPortUntil = default;
        return group;
    }

    private static TaskForce OtherGroup(CampaignSim sim, TaskForce his) =>
        sim.State.TaskForces.First(t => t != his && sim.State.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && !Career.Commands(sim.State, t));

    // The AI's choice stood in for: Core.Tests pins who is sent.
    private static void Helper(CampaignSim sim, TaskForce helper)
    {
        sim.Admiralty.FindHelper = g => helper;
        sim.Admiralty.SendHelper = (h, g, key, what) => true;
    }

    public static void AskForAGroupStates()
    {
        CampaignSim theatre = NewSim();
        TaskForce anyGroup = theatre.State.TaskForces.First(t => theatre.State.IsPlayerSide(t.SideId) && t.Ships.Count > 0);
        var none = new GroupHelpAsk(theatre, anyGroup, f => null);
        Assert.True(none.ButtonVisibility == Visibility.Collapsed && none.RunningVisibility == Visibility.Collapsed && none.GreyedVisibility == Visibility.Collapsed, "Theatre Commander: none");

        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        TaskForce group = OwnGroup(sim), helper = OtherGroup(sim, group);
        CommandNode superior = Career.SuperiorNode(state);
        Helper(sim, helper);
        sim.Admiralty.GroupRefuseOdds = 0;
        ImageSource face = new BitmapImage();
        int asks = 0;
        var ask = new GroupHelpAsk(sim, group, f => { asks++; return face; });

        // Available, its rule in the tip.
        Assert.True(ask.ButtonVisibility == Visibility.Visible && ask.Text == "Ask for a group" && ask.Tip.Contains("your sector's nearest free group") && ask.Tip.Contains("24 h") && ask.Tip.Contains("48 h")
                    && ask.Tip.Contains(sim.Admiralty.SuperiorTitle()), ask.Tip);
        int builds = ask.Builds, looks = ask.FreeLooks;
        for (int i = 0; i < 8; i++)
            ask.Refresh();
        Assert.True(ask.Builds == builds && ask.FreeLooks == looks, "idle ticks do nothing");
        state.Now = state.Now.AddMinutes(GroupHelpAsk.FreeEveryMinutes);
        ask.Refresh();
        Assert.True(ask.FreeLooks == looks + 1, "the costly look on the slow clock only");

        // Refused, in his voice, his portrait, for an hour.
        sim.Admiralty.GroupRefuseOdds = 1;
        ask.AskCommand.Execute(null);
        // (The no starts a 12 h wait: greyed with its reason, his words above it.)
        Assert.True(ask.SaidVisibility == Visibility.Visible && ask.SaidLine.StartsWith("“") && ask.SaidWho.StartsWith(sim.Admiralty.SuperiorTitle()) && ask.ButtonVisibility == Visibility.Collapsed
                    && ask.GreyedVisibility == Visibility.Visible && ask.Reason.StartsWith("No other group can be asked for before"), $"refused ({ask.SaidLine}; {ask.Reason})");
        Assert.True(superior == null || Commanders.PersonOf(state, superior) == null || ask.SaidPortraitVisibility == Visibility.Visible && ReferenceEquals(ask.SaidPortrait, face), "his portrait");
        Assert.True(state.Messages.Any(m => m.Text.Contains(ask.SaidLine.Trim('“', '”'))), "in Messages");
        state.Now = state.Now.AddMinutes(61);
        ask.Refresh();
        Assert.True(ask.SaidVisibility == Visibility.Collapsed, "gone after the hour");

        // No free group, greyed with the reason.
        state.Command.NoHelpBefore = default;
        sim.Admiralty.FindHelper = g => null;
        state.Now = state.Now.AddMinutes(GroupHelpAsk.FreeEveryMinutes);
        ask.Refresh();
        Assert.True(ask.GreyedVisibility == Visibility.Visible && ask.ButtonVisibility == Visibility.Collapsed && ask.Text == "Ask for a group" && ask.Tip == "No free group in your sector"
                    && ask.Reason == "No free group in your sector: all have work or are in port." && ask.ReasonVisibility == Visibility.Visible, $"none free ({ask.Reason})");

        // Asked for, the state in the button's place, the Overview's line.
        Helper(sim, helper);
        sim.Admiralty.GroupRefuseOdds = 0;
        state.Now = state.Now.AddMinutes(GroupHelpAsk.FreeEveryMinutes);
        ask.Refresh();
        Assert.True(ask.ButtonVisibility == Visibility.Visible, "(free again)");
        ask.AskCommand.Execute(null);
        string clock = TimeText.Clock(state.Command.Help.Until);
        Assert.True(ask.RunningVisibility == Visibility.Visible && ask.ButtonVisibility == Visibility.Collapsed && ask.GreyedVisibility == Visibility.Collapsed && ask.Text == $"{helper.Name} following you until {clock.TrimEnd('Z')}", ask.Text);
        Assert.True(ask.Tip == $"{helper.Name} is following you until {clock}" && ask.Until == $"Until {clock}" && ask.With.StartsWith($" · {helper.Name},"), $"{ask.Until}{ask.With}");
        if (helper.AtSea)
            Assert.True(ask.With.EndsWith(" nm astern"), ask.With);
        else
            Assert.True(ask.With.Contains("sailing from"), ask.With);

        // Reopened: running still.
        Assert.True(new GroupHelpAsk(sim, group, f => face).RunningVisibility == Visibility.Visible, "reopened");

        // Live: it ends, the wait.
        state.Now = state.Command.Help.Until.AddMinutes(1);
        sim.Admiralty.Update(0);
        ask.Refresh();
        DateTime until = state.Command.NoHelpBefore;
        Assert.True(ask.GreyedVisibility == Visibility.Visible && ask.RunningVisibility == Visibility.Collapsed && ask.Until == "" && ask.Reason.Contains(TimeText.At(until, state.Now)), $"the wait ({ask.Reason})");
        state.Now = until.AddMinutes(1);
        ask.Refresh();
        Assert.True(ask.ButtonVisibility == Visibility.Visible && ask.GreyedVisibility == Visibility.Collapsed, "free again after the wait");

        // In port: none.
        group.PortId = state.Definition.bases.First(b => b.kind == BaseKind.NavalBase && state.OwnerOf(b.id) == state.PlayerSideId).id;
        ask.Refresh();
        Assert.True(ask.ButtonVisibility == Visibility.Collapsed && ask.GreyedVisibility == Visibility.Collapsed && ask.RunningVisibility == Visibility.Collapsed, "from a group of his at sea only");
        NothingLogged("Ask for a group");
    }

    public static void AskForAGroupOneAtATimeAndAboveHisSector()
    {
        CampaignSim sim = NewSim(CommandLevel.Sector);
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        Assert.True(tree.PlayerNode.Level == CommandLevel.Sector, "(a sector post)");
        List<TaskForce> own = state.TaskForces.Where(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t)).Take(2).ToList();
        Assert.True(own.Count == 2, $"(two groups of his: {own.Count})");
        foreach (TaskForce t in own)
        {
            if (!t.AtSea)
                sim.Orders.Sortie(t);
            t.PortId = null;
            t.Route.Clear();
            t.LeavingPortUntil = default;
        }
        TaskForce helper = OtherGroup(sim, own[0]);
        Helper(sim, helper);
        sim.Admiralty.GroupRefuseOdds = 0;
        var first = new GroupHelpAsk(sim, own[0], f => null);
        var second = new GroupHelpAsk(sim, own[1], f => null);
        Assert.True(first.Tip.Contains("another sector of your fleet"), first.Tip);
        sim.Admiralty.FindHelper = g => null;
        state.Now = state.Now.AddMinutes(GroupHelpAsk.FreeEveryMinutes);
        first.Refresh();
        Assert.True(first.Reason.StartsWith("No free group in the other sectors of your fleet"), first.Reason);
        Helper(sim, helper);
        state.Now = state.Now.AddMinutes(GroupHelpAsk.FreeEveryMinutes);
        first.Refresh();
        first.AskCommand.Execute(null);
        second.Refresh();
        Assert.True(first.RunningVisibility == Visibility.Visible && second.GreyedVisibility == Visibility.Visible && second.Reason.StartsWith("One at a time:") && second.Reason.Contains(helper.Name), second.Reason);
        NothingLogged("one at a time");
    }

    public static void TheTaskForcePanelBindsAskForAGroup()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string xaml = File.ReadAllText(Path.Combine(repo, "src", "UI", "Details", "TaskForceDetails.xaml"));
        foreach (string name in System.Text.RegularExpressions.Regex.Matches(xaml, @"\{Binding GroupHelp\.(\w+)").Select(m => m.Groups[1].Value).Distinct())
            Assert.True(typeof(GroupHelpAsk).GetProperty(name, BindingFlags.Public | BindingFlags.Instance) != null, $"GroupHelp.{name}");
        foreach (string needed in new[] { "GroupHelp.AskCommand", "GroupHelp.ButtonVisibility", "GroupHelp.RunningVisibility", "GroupHelp.GreyedVisibility", "GroupHelp.SaidVisibility", "GroupHelp.SaidPortrait", "GroupHelp.Reason" })
            Assert.True(xaml.Contains(needed), needed);
        Assert.True(xaml.IndexOf("AirCover.RunningVisibility", StringComparison.Ordinal) < xaml.IndexOf("GroupHelp.AskCommand", StringComparison.Ordinal), "next to Ask for air cover");
        string model = File.ReadAllText(Path.Combine(repo, "src", "UI", "Details", "TaskForceDetailsViewModel.cs"));
        Assert.True(model.Contains("public GroupHelpAsk GroupHelp") && model.Contains("Label = \"Group with you\", Lead = GroupHelp.Until"), "the Overview's line");
    }
}
