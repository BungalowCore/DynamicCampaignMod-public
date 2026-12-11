using System.IO;

// ((Rework G7) What the game-only files (the map's layer, the orders' list, the MISSION panel) rely on and no test can run here: read from their source, as XamlTests does.)
internal static class LandStrikeWiringTests
{
    private static string UiRoot => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestPaths.Campaign("east_asia_1985")), "..", "..", "..", "src", "UI"));

    private static string Source(params string[] path) => File.ReadAllText(Path.Combine(UiRoot, Path.Combine(path)));

    public static void TheStrikeListKnowsTheLandSites()
    {
        string menu = Source("Map", "OrdersMenu.cs");
        Assert.True(menu.Contains("$\"strike:site:{orderId}\"") && menu.Contains("sim.Missions.StrikeSite(flight, orderId)") && menu.Contains("$\"seastrike:site:{orderId}\"") && menu.Contains("sim.Missions.StrikeSite(group, orderId, fire)"),
                    "a site in the list, for a flight and for a salvo");
        Assert.True(menu.Contains("Admiralty.OrderedFirst(") && menu.Contains("choice.StrikeOrder = sim.Admiralty.StrikeOrderOn("), "the ordered target first, marked");
        Assert.True(menu.Contains("mission == MissionKind.StrikeBase || mission == MissionKind.StrikeSite"), "a site under way lights the chip");
        Assert.True(menu.Contains("size.Under = new[] { \"seastrike\", \"seastrikerail\" }"), "the salvo shown with the chip a site's row is under");
    }

    // ((Rework G10) A junction under an order is a row of the plain rail lists, first, marked; the panel says none defends it.)
    public static void ThePlainRailListsKnowTheJunctionOrdered()
    {
        string menu = Source("Map", "OrdersMenu.cs"), panel = Source("Mission", "MissionPanelViewModel.cs");
        Assert.True(menu.Contains("Admiralty.OrderedFirst(reachable.Where(node => sim.Admiralty.RailOrderOn(flight.SideId, node.id) != null), reachable, EscortChoices)"), "a flight's list: the ordered first");
        Assert.True(menu.Contains("Admiralty.OrderedFirst(railInReach.Where(x => sim.Admiralty.RailOrderOn(group.SideId, x.Node.id) != null), railInReach, EscortChoices)"), "a group's list: the ordered first");
        Assert.True(menu.Contains("choice.StrikeOrder = sim.Admiralty.RailOrderOn(flight.SideId, node.id)") && menu.Contains("choice.StrikeOrder = sim.Admiralty.RailOrderOn(group.SideId, node.id)"), "marked, both lists");
        Assert.True(panel.Contains("\"none: no SAM site covers a rail junction\""), "the preview's Defences");
    }

    // ((Rework G10) The panel's line over a flight going home is the core's, which has none for a sortie of a squadron on a front (FrontSupportTests.NoTankerLineOverASortieOfASquadronOnTheFront); its own words would be for every flight.)
    public static void TheMissionPanelAsksTheFrontsForItsGoingHomeLine()
    {
        string panel = Source("Mission", "MissionPanelViewModel.cs");
        Assert.True(panel.Contains("step = _sim.Supports.GoingHomeStep(going);"), "the going-home line from FrontSupports");
        Assert.True(!panel.Contains("a tanker can still be sent to it"), "no words of its own");
    }

    public static void TheMissionPanelReadsASiteRowAsNoBase()
    {
        string panel = Source("Mission", "MissionPanelViewModel.cs");
        int site = panel.IndexOf("if (choice.Site != null)\n", System.StringComparison.Ordinal) is int at && at >= 0 ? at : panel.IndexOf("if (choice.Site != null)\r\n", System.StringComparison.Ordinal);
        int parser = panel.IndexOf("choice.Key.Substring(choice.Key.IndexOf(':') + 1)", System.StringComparison.Ordinal);
        Assert.True(site >= 0 && parser > site, "the key's parser comes after the site's own case: everything after ':' reads as a base id");
        Assert.True(panel.Contains("LandSites.PreviewWhere(choice.Site)") && panel.Contains("Value = _sim.Admiralty.SiteDefences(choice.Site)"), "its Where and Defences, as its card");
        Assert.True(panel.Contains("_sim.Strikes.SalvoWeight(group, at, choice.Salvo)") && panel.Contains("_sim.Strikes.LoadWeight((Flight)Mover)"), "the verdict's weight from the salvo or the load");
    }

    public static void TheMapLayerDrawsWhatTheMarksSay()
    {
        string layer = Source("Map", "AdmiraltyLayer.cs"), ui = Source("CampaignUI.cs");
        Assert.True(layer.Contains("AdmiraltyMarks.Of(_sim.Admiralty, _highlight, AreasOn)") && layer.Contains("SiteSymbol(order.StrikeTarget, order.Area,") && layer.Contains("Geometry.Parse(LandSites.Glyph(kind))"), "what it draws, the type's symbol as geometry");
        Assert.True(layer.Contains("if (signature == _signature || map == null)"), "made again on a change of its signature only");
        Assert.True(ui.Contains("_admiraltyLayer.Hidden = _scene != null;") && ui.Contains("_admiraltyLayer.AreasOn = Game.Session.ModOptions.Current.ShowOrderAreas;"), "the option hides only the rings and titles");
    }
}
