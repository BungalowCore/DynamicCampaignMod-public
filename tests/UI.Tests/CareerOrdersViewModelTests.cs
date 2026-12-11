using System;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Report;
using Noesis;

// (Rework G4) The order paper in Career over the real East Asia 1985 campaign: a Captain's with
// Show on map and ACKNOWLEDGE only, a higher post's as before, its Decline costing points. (The promotion paper's Decline: Core's
// CareerOrdersTests; its view model isn't built into this project.)
internal static class CareerOrdersViewModelTests
{
    private sealed class Pictures : IPaperPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Paper() => _image;
        public ImageSource Emblem(string navyId) => _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public object KindIcon(char kind, bool ours) => null;
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    // A Career game at its default post (a task force).
    private static CampaignSim NewSim()
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        Promotions.Tick(sim.State, sim.Catalog);
        return sim;
    }

    // An order under way, as a Captain's is issued.
    private static AdmiraltyOrder UnderWay(CampaignSim sim)
    {
        CampaignState state = sim.State;
        BaseDefinition sasebo = state.Definition.bases.First(b => b.name == "Sasebo");
        var order = new AdmiraltyOrder
        {
            Id = state.NextId(), SideId = state.PlayerSideId, Kind = OrderKind.Intercept, Title = "Intercept the enemy group", Briefing = "Intercept it.",
            Status = OrderStatus.Active, Offered = state.Now, Issued = state.Now, Deadline = state.Now.AddHours(18), DurationHours = 18, RewardPoints = 60,
            Area = new GeoPoint(sasebo.lat, sasebo.lon), AreaNm = 30, Required = 2,
        };
        state.AdmiraltyOrders.Add(order);
        return order;
    }

    public static void ACaptainsOrderPaperOnlyAcknowledges()
    {
        CampaignSim sim = NewSim();
        Assert.True(sim.State.Command.PlayerNode?.Level == CommandLevel.TaskForce, "(a task force's post)");
        AdmiraltyOrder order = UnderWay(sim);
        int closed = 0;
        var paper = new BriefingViewModel(sim, new Pictures(), order, null, () => closed++, t => { }, p => { });
        Assert.True(paper.SecondVisibility == Visibility.Collapsed && paper.ThirdVisibility == Visibility.Collapsed && paper.MainText == "ACKNOWLEDGE"
                    && paper.MainVisibility == Visibility.Visible && paper.ShowVisibility == Visibility.Visible, $"Show and ACKNOWLEDGE: {paper.SecondVisibility} {paper.ThirdVisibility} {paper.MainText}");
        paper.MainCommand.Execute(null);
        Assert.True(closed == 1 && order.Seen, "acknowledged: closed, seen");
        // Done: the paper as an answered one (Close).
        order.Status = OrderStatus.Completed;
        paper.Refresh();
        Assert.True(paper.SecondText == "Close" && paper.SecondVisibility == Visibility.Visible && paper.MainVisibility == Visibility.Collapsed, $"ended: {paper.SecondText}");

        // A sector's post: offered as before, Decline at 2 promotion points.
        CommandTree tree = sim.State.Command;
        Assert.True(Career.SetPlayerNode(sim.State, tree.Nodes.First(n => n.Level == CommandLevel.Sector), tell: false) == null, "(a sector's post)");
        AdmiraltyOrder offered = UnderWay(sim);
        offered.Status = OrderStatus.Offered;
        offered.OfferLapses = sim.State.Now.AddHours(12);
        var higher = new BriefingViewModel(sim, new Pictures(), offered, null, () => { }, t => { }, p => { });
        Assert.True(higher.SecondText == "Later" && higher.ThirdText == "Decline" && higher.ThirdTip == "Turn it down: 2 promotion points" && higher.MainText == "ACCEPT",
                    $"offered: {higher.SecondText} / {higher.ThirdTip} / {higher.MainText}");
    }
}
