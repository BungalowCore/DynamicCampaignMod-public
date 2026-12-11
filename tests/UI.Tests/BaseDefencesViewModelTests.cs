using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Base;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// The base screen's Defences tab: what stands, what is for sale and why not, live, as the real state changes.
internal static class BaseDefencesViewModelTests
{
    // The game's pictures: a type's profile for some, the placeholder letters for others.
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public (string, string, string) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => StableHash.Of(unitIni) % 2 == 0 ? _image : null;
        public ImageSource Flag(string nation) => _image;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private sealed class Faces : IAdmiraltyPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Portrait(string file) => file == null ? null : _image;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => path == null ? null : _image;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Profile(string unitIni) => unitIni == null ? null : _image;
        public ImageSource Chart(byte[] rgba, int width, int height) => _image;
        public void Alert(string message) { }
    }

    private static CampaignSim NewSim(bool career = false)
    {
        var catalog = SnapshotCatalog.Load(1985);
        CampaignDefinition real = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new DynamicCampaignMod.Core.Geo.NavGrid(DynamicCampaignMod.Core.Geo.Heightmap.Load(real.bounds, TestPaths.Heightmap), real.bounds);
        var sim = new CampaignSim(StateFactory.Create(real, catalog, new StartOptions { NewRules = true }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        if (career)
            sim.State.Mode = CampaignMode.Career;
        return sim;
    }

    private static BaseDefinition NavalBase(CampaignSim sim) =>
        sim.State.Definition.bases.First(b => b.kind == BaseKind.NavalBase && sim.State.OwnerOf(b.id) == sim.State.PlayerSideId && b.nation == "US" && !sim.State.IsDepot(b) && sim.Invasions.StoredAt(b).Count > 0);

    private static BaseScreenViewModel Open(CampaignSim sim, BaseDefinition b, Func<bool> allowed = null)
    {
        var model = new BaseScreenViewModel(sim, b, new Pictures(), new Faces(), t => { }, ini => { }, t => { }, (x, a) => { }, allowed);
        model.Refresh();
        model.Tabs.Choose(model.DefencesTab);
        model.Refresh();
        return model;
    }

    private static List<DefenceRow> Offers(BaseDefencesPanel panel) => panel.ForSale.SelectMany(g => g.Rows).ToList();

    private static List<DefenceRow> Stood(BaseDefencesPanel panel) => panel.Standing.SelectMany(g => g.Rows).ToList();

    private static void Press(DefenceRow row)
    {
        Assert.True(row.BuyVisibility == Visibility.Visible && row.BuyCommand.CanExecute(null), $"{row.Name} can be pressed");
        row.BuyCommand.Execute(null);
    }

    // Open: the tab after Stocks, what stands by group with its gauges and count, what's for sale in every group with its price and days; every filter; on a real unit's picture or its letters.
    public static void TheTabShowsWhatStandsAndWhatIsForSale()
    {
        CampaignSim sim = NewSim();
        BaseDefinition b = NavalBase(sim);
        BaseScreenViewModel model = Open(sim, b);
        BaseDefencesPanel panel = model.Defences;
        Assert.True(model.Tabs.Items.Select(t => t.Name).SequenceEqual(new[] { "Fleet", "Air", "Base", "Stocks", "Defences", "Refits", "Command" }), "the tab after Stocks");
        Assert.True(model.DefencesTab.Visibility == Visibility.Visible && model.CommandTab.Visibility == Visibility.Collapsed, "it shows when chosen");
        Assert.True(model.Header[3].Key == "POINTS" && model.Header[3].Value == $"{sim.State.PointsOf(sim.State.PlayerSideId):N0}" && model.Header[4].Key == "", $"the points box in WEAPONS' place: {model.Header[3].Key} {model.Header[3].Value}");
        model.Tabs.Choose(model.FleetTab);
        model.Refresh();
        Assert.True(model.Header[3].Key == "WEAPONS", "only on this tab");
        model.Tabs.Choose(model.DefencesTab);
        model.Refresh();
        Assert.True(model.Header[3].Key == "POINTS", "again on it");
        int used = sim.Invasions.PlacesUsed(b), stored = sim.Invasions.StoredAt(b).Count;
        Assert.True(used == stored && panel.Used == $"{used} places used" && panel.PlacesGauge.Text == $"{used} of 12" && model.DefencesTab.Count == $"{used} / 12", $"{panel.Used} · {panel.PlacesGauge.Text} · {model.DefencesTab.Count}");
        Assert.True(Stood(panel).Count == stored && Stood(panel).All(r => r.Source == "START" && r.State == "stands" && r.Sub.Length > 0), "each stored unit a row");
        Assert.True(panel.Standing.Any(g => g.Title == "Troops" && g.Line.Contains("not for sale") && g.Line.Contains("not counted") && g.Line.Contains("48 h")), "the troops' line");
        Assert.True(panel.ClosedVisibility == Visibility.Collapsed && panel.ShopVisibility == Visibility.Visible && panel.BuyNote == "takes effect when it arrives", "the shop open");
        Assert.True(panel.ForSale.Select(g => g.Title).SequenceEqual(new[] { "SAM sites", "Radars", "Anti-ship", "Guns" }), string.Join(",", panel.ForSale.Select(g => g.Title)));
        DefenceGroup antiShip = panel.ForSale.Single(g => g.Title == "Anti-ship");
        Assert.True(antiShip.Rows.Count == 0 && antiShip.Note == "the game has none for the United States" && antiShip.LineVisibility == Visibility.Visible, antiShip.Note);
        DefenceRow hawk = Offers(panel).Single(r => r.Name == "Hawk battery");
        Assert.True(hawk.Points == "60" && hawk.Takes == "4 days" && hawk.Sub.Contains("launchers and radar as one") && hawk.Refused == null && hawk.Opacity == 1, $"{hawk.Points} {hawk.Takes} {hawk.Sub}");
        Assert.True(Offers(panel).Single(r => r.Name == "M163 Vulcan").Takes == "1 day" && Offers(panel).Single(r => r.Name == "M110 203 mm").Takes == "1.5 days", "the days as designed");
        Assert.True(Offers(panel).All(r => r.Profile != null || r.Placeholder is "SAM" or "RDR" or "GUN"), "a picture, else the letters");

        panel.Filters[1].Command.Execute(null);
        Assert.True(panel.Filters[1].On && !panel.Filters[0].On && panel.ForSale.Select(g => g.Title).SequenceEqual(new[] { "SAM sites" }), "SAM sites only");
        panel.Filters[2].Command.Execute(null);
        Assert.True(panel.ForSale.Single().Title == "Radars", "radars only");
        panel.Filters[3].Command.Execute(null);
        Assert.True(panel.ForSale.Single().Title == "Anti-ship" && panel.ForSale.Single().Rows.Count == 0 && panel.ForSale.Single().Line.Length > 0, "anti-ship: the line why none");
        panel.Filters[4].Command.Execute(null);
        Assert.True(panel.ForSale.Single().Title == "Guns", "guns only");
        panel.Filters[0].Command.Execute(null);
        Assert.True(panel.ForSale.Count == 4, "all again");
    }

    // Buy: paid at once, the row on order with its arrival, the count kept, refreshed live as the campaign moves on, then standing as BOUGHT; no rebuild on an idle tick.
    public static void BuyingShowsOnOrderThenStands()
    {
        CampaignSim sim = NewSim();
        BaseDefinition b = NavalBase(sim);
        sim.State.Points[sim.State.PlayerSideId] = 500;
        BaseScreenViewModel model = Open(sim, b);
        BaseDefencesPanel panel = model.Defences;
        int builds = panel.Builds;
        model.Refresh();
        model.Refresh();
        Assert.True(panel.Builds == builds, "nothing rebuilt on an idle tick");
        int used = sim.Invasions.PlacesUsed(b);
        Press(Offers(panel).First(r => r.Name == "AN/TPS-43"));
        Assert.True(sim.State.PointsOf(sim.State.PlayerSideId) == 500 - 15 && panel.Message.Contains("ordered"), panel.Message);
        DefenceGroup coming = panel.Standing.Single(g => g.Title == "On order");
        Assert.True(coming.Rows.Single().State.StartsWith("on order · ") && coming.Rows.Single().OnOrder && panel.Used == $"{used} places used · 1 more on order", $"{coming.Rows.Single().State} / {panel.Used}");
        sim.State.Now = sim.State.Now.AddDays(3);
        sim.Shipyards.Update();
        model.Refresh();
        Assert.True(panel.Standing.All(g => g.Title != "On order") && panel.Standing.Single(g => g.Title == "Radars").Rows.Single().Source == "BOUGHT", "arrived: in its group, BOUGHT");
        Assert.True(panel.PlacesGauge.Text == $"{used + 1} of 12" && model.DefencesTab.Count == $"{used + 1} / 12" && model.DefencesLine.Contains("Air sight 250 nm"), $"{panel.PlacesGauge.Text} / {model.DefencesLine}");
        // The radar site struck: the line says so at once.
        sim.State.LandSiteEffects.Add(new LandSiteEffect { Kind = LandTargetKind.EarlyWarningRadar, BaseId = sim.Invasions.PlaceKey(b), SideId = sim.State.PlayerSideId, Until = sim.State.Now.AddHours(48) });
        model.Refresh();
        Assert.True(model.DefencesLine.EndsWith($"Air sight {LandSites.RadarAirNm:0} nm."), model.DefencesLine);
    }

    // Full, short of points, SAM sites full, orders not allowed now: greyed with the reason, the button gone.
    public static void ARowYouCannotBuyStaysListedWithWhy()
    {
        CampaignSim sim = NewSim();
        BaseDefinition b = NavalBase(sim);
        string key = sim.Invasions.PlaceKey(b), side = sim.State.PlayerSideId;
        void Add(string unit) => sim.State.Defenders[key].Add(new BaseDefender { Id = sim.State.NextDefenderId(), SideId = side, UnitIni = unit, Kind = Invasions.KindOf(unit), Bought = true });
        sim.State.Points[side] = 30;
        BaseScreenViewModel model = Open(sim, b);
        BaseDefencesPanel panel = model.Defences;
        DefenceRow nike = Offers(panel).Single(r => r.Name == "Nike Hercules");
        Assert.True(nike.Refused == "10 points short" && nike.Opacity == 0.5 && nike.BuyVisibility == Visibility.Collapsed && nike.RefusedVisibility == Visibility.Visible, nike.Refused);
        Assert.True(Offers(panel).Single(r => r.Name == "AN/TPS-43").Refused == null, "a radar can be paid for");
        sim.State.Points[side] = 500;
        while (sim.Invasions.SamSitesAt(b) < 5)
            Add("usa_sam_site_nike_hercules");
        model.Refresh();
        Assert.True(Offers(panel).Single(r => r.Name == "Nike Hercules").Refused == "SAM sites full (5 of 5)" && panel.SamsGauge.Full && panel.SamsGauge.Share == 1, Offers(panel).Single(r => r.Name == "Nike Hercules").Refused);
        while (sim.Invasions.PlacesUsed(b) < 12)
            Add("usa_radar_tps-43");
        model.Refresh();
        Assert.True(Offers(panel).All(r => r.Refused == "Naval base full") && panel.BuyNote == "full: lose one to buy one" && panel.PlacesGauge.Full, panel.BuyNote);
        sim.State.Defenders[key].RemoveAt(sim.State.Defenders[key].Count - 1);
        bool allowed = false;
        BaseScreenViewModel fast = Open(sim, b, () => allowed);
        Assert.True(Offers(fast.Defences).Any(r => r.Refused == "Not now"), "fast-forwarding: not now");
        allowed = true;
        fast.Refresh();
        Assert.True(Offers(fast.Defences).Any(r => r.Refused == null), "back with the orders");
    }

    // In Career, a base outside the post's command: what stands and is on order, no prices.
    public static void AnotherCommandSeesItReadOnly()
    {
        CampaignSim sim = NewSim(career: true);
        BaseDefinition b = NavalBase(sim);
        CommandTree tree = sim.State.Command;
        tree.Sync(sim.State);
        tree.PlayerNodeId = tree.NodeOf(sim.State.TaskForces.First(t => t.SideId == sim.State.PlayerSideId && t.Convoy == null).Id).Id;
        Assert.True(!Career.CommandsBase(sim.State, b.id), "(outside the post)");
        BaseScreenViewModel model = Open(sim, b);
        BaseDefencesPanel panel = model.Defences;
        Assert.True(panel.ClosedVisibility == Visibility.Visible && panel.ShopVisibility == Visibility.Collapsed && panel.Closed.Contains("outside your command") && panel.ClosedSub.Contains("on order"), panel.Closed);
        Assert.True(panel.ForSale.Count == 0 && Stood(panel).Count == sim.Invasions.StoredAt(b).Count, "what stands, no prices");
    }

    // The base lost while the window is open: nothing to buy, nothing left of the store, no error; closed and opened again the same; a chosen tab survives the tick.
    public static void ABaseLostWhileOpenAndReopened()
    {
        CampaignSim sim = NewSim();
        BaseDefinition b = NavalBase(sim);
        BaseScreenViewModel model = Open(sim, b);
        BaseDefencesPanel panel = model.Defences;
        string enemy = sim.State.Definition.sides.First(s => s.id != sim.State.PlayerSideId).id;
        sim.Invasions.Capture(b, enemy, new List<GroundUnit>());
        model.Refresh();
        Assert.True(panel.Closed.Contains("no longer ours") && panel.ForSale.Count == 0 && Stood(panel).Count == 0, panel.Closed);
        DefenceRow none = Offers(panel).FirstOrDefault();
        Assert.True(none == null, "no row left to press");
        sim.Invasions.Capture(b, sim.State.PlayerSideId, new List<GroundUnit>());
        BaseScreenViewModel again = Open(sim, b);
        Assert.True(again.Defences.ClosedVisibility == Visibility.Collapsed && Stood(again.Defences).Count == 0 && again.Defences.Standing.Any(g => g.Title == "Troops"), "retaken: only its troops, and the shop open");
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }
}
