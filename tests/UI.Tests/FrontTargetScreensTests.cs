using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// (Rework G10, stage A) The three front targets on the real view models: the offer's card and briefing in
// their words, the map's markers while an order runs, and the plain rail list marking the junction ordered.
internal static class FrontTargetScreensTests
{
    private sealed class Pictures : IAdmiraltyPictures, IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public ImageSource Portrait(string file) => null;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => null;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) { }
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => null;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private const string Blue = "blue";

    private static Func<string, LoadoutSpec[]> Loads => ini => ini == "usaf_b-52g" || ini == "a6e"
        ? new[] { new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 } }
        : new LoadoutSpec[0];

    private static NavGrid _nav;

    private static void InWar(Action<CampaignSim> test, bool sams = false)
    {
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            definition.warPlan = new List<WarPlanEntry>();
            if (!sams)
                definition.ground.airDefence.Clear();
            _nav ??= new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
            var catalog = new FixedCatalog();
            var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), _nav, catalog);
            sim.Weather.Sample = (p, utc) => default;
            sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
            sim.State.NextOperation = sim.State.Now.AddDays(30);
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    private static AdmiraltyViewModel Model(CampaignSim sim) => new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });

    private static void Ticks(AdmiraltyViewModel model, int n = 2)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static string Fact(AdmiraltyViewModel model, string label) => model.Brief.Facts.Single(f => f.Label == label).Value;

    private static AdmiraltyOrder Site(CampaignSim sim, LandTargetKind kind, string chip = "Serves the front", string why = "It serves the front.") =>
        sim.Admiralty.OfferSite(Blue, sim.Admiralty.SitesFor(Blue, kind).First(), chip, why);

    private static void Accept(CampaignSim sim, AdmiraltyOrder order)
    {
        if (order.Status == OrderStatus.Offered)
            Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
    }

    public static void EveryFrontGlyphIsGeometry()
    {
        foreach (LandTargetKind kind in LandSites.FrontKinds)
            Assert.True(!string.IsNullOrEmpty(LandSites.Glyph(kind)) && Geometry.Parse(LandSites.Glyph(kind)) != null, $"{kind}'s symbol");
    }

    public static void ARailOrderReadsAsDesigned() => InWar(sim =>
    {
        AdmiraltyOrder order = Site(sim, LandTargetKind.RailJunction, "Feeds the Korea front", "The rail through Pyongyang feeds the enemy on the Korea front, and your aircraft or missiles reach it.");
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Tag == "STRIKE" && card.Title == $"Cut the rail at {order.SiteName}" && card.Situation == "Rail junction · up to 5 days" && card.Chips.Single() == "Feeds the Korea front", $"{card.Tag} {card.Title} {card.Situation}");
        card.SelectCommand.Execute(null);
        OrderBrief b = model.Brief;
        Assert.True(b.Text == $"Land one strike of 200 or more on the rail junction at {order.SiteName} within 5 days: four Tomahawks or one A-6E load.", b.Text);
        Assert.True(b.EffectVisibility == Visibility.Visible && b.Effect == order.SiteEffect && b.Effect.Contains("24 to 48 hours"), b.Effect);
        Assert.True(b.How.Contains("Strike a rail target in MISSION") && b.HowNote == "A rail junction is undefended: no SAMs, and no report. A hit carries out this order.", b.HowNote);
        Assert.True(Fact(model, "DEFENCES") == "none: no SAM site covers a rail junction", Fact(model, "DEFENCES"));
    });

    public static void ASamOrderHasBothChipsAndWhatWasSeen() => InWar(sim =>
    {
        foreach (BaseDefinition b in sim.State.Definition.bases.Where(x => sim.State.OwnerOf(x.id) == "red"))
            sim.Invasions.SatelliteLook(Blue, b, DynamicCampaignMod.Core.Intel.SatelliteKind.Elint);
        AdmiraltyOrder order = Site(sim, LandTargetKind.SamSite, "SAMs seen at the base");
        order.StrikeChip2 = "Serves the front";
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Chips.SequenceEqual(new[] { "SAMs seen at the base", "Serves the front" }) && card.Situation == "SAM site · up to 5 days", string.Join(" | ", card.Chips));
        card.SelectCommand.Execute(null);
        BaseSighting seen = sim.State.IntelOf(Blue).Bases[LandSites.PlaceKey(sim.State, sim.State.Base(order.SiteBaseId))];
        Assert.True(Fact(model, "DEFENCES") == $"{seen.SamSites} SAM site{(seen.SamSites == 1 ? "" : "s")} (as heard)", Fact(model, "DEFENCES"));
        Assert.True(model.Brief.Effect.StartsWith("A hit silences ") && model.Brief.Effect.EndsWith("'s SAMs for 48 hours."), model.Brief.Effect);
        Assert.True(model.Brief.How == Admiralty.StrikeHow, "flown as a base strike");
    }, sams: true);

    public static void AReservesOrderSaysItsMarkIsNotThem() => InWar(sim =>
    {
        AdmiraltyOrder order = Site(sim, LandTargetKind.Reserves);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Title.StartsWith("Strike the enemy reserves near ") && card.Situation == "Reserves · up to 5 days", card.Title);
        card.SelectCommand.Execute(null);
        Assert.True(model.Brief.Text.Contains("nearest them, not their position, and stands on the map only while this order runs."), model.Brief.Text);
        Assert.True(Fact(model, "DEFENCES") == "never seen", Fact(model, "DEFENCES"));
        Assert.True(model.Brief.Pins.Last().Name == order.SiteBy.Substring("near ".Length), "the chart names the place");
    });

    // The chart of a rail junction or a reserve has the front on it; a SAM site's and any other's don't.
    public static void AFrontTargetsChartDrawsTheFront() => InWar(sim =>
    {
        AdmiraltyOrder rail = Site(sim, LandTargetKind.RailJunction);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        model.Offers.Single(c => c.Order == rail).SelectCommand.Execute(null);
        Ticks(model);
        Assert.True(model.Brief.FrontLine != null, "a rail junction's: the front");
        StartMap.Frame frame = AdmiraltyList.ChartFrame(rail.Area, rail.AreaNm, default, 0, sim.State.Definition.bounds);
        string line = AdmiraltyList.FrontLineOnChart(sim.Fronts, frame);
        Assert.True(line != null && line.StartsWith("M") && Geometry.Parse(line) != null, "path data");
        sim.Admiralty.Decline(rail);
        AdmiraltyOrder factory = Site(sim, LandTargetKind.Factory);
        Ticks(model);
        model.Offers.Single(c => c.Order == factory).SelectCommand.Execute(null);
        Ticks(model);
        Assert.True(model.Brief.FrontLine == null, "any other's: none");
    });

    // The map: a marker only while its order runs, in G7's style: the ring, the title, "No strike of 200 yet" under it, the symbol and the name.
    public static void TheMarksShowAFrontTargetWhileItRuns() => InWar(sim =>
    {
        foreach (LandTargetKind kind in new[] { LandTargetKind.RailJunction, LandTargetKind.Reserves })
        {
            AdmiraltyOrder order = Site(sim, kind);
            Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, areasOn: true).Sites.Count == 0, $"{kind} on offer: nowhere on the map");
            Accept(sim, order);
            AdmiraltyMarks marks = AdmiraltyMarks.Of(sim.Admiralty, 0, areasOn: true);
            AreaMark ring = marks.Areas.Single(m => m.Order == order);
            Assert.True(marks.Sites.Single() == order && ring.Colour.Equals(AdmiraltyMarks.Offensive) && ring.Title == order.Title && ring.Progress == "No strike of 200 yet", $"{kind}: {ring.Progress}");
            Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, areasOn: false).Sites.Single() == order, $"{kind}: its symbol stays with the order areas off");
            order.Status = OrderStatus.Completed;
            Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, areasOn: true).Sites.Count == 0, $"{kind}: ended, gone");
        }
    });

    // The plain Strike a rail target list reads the order: a row of it, not of Strike a base; the verdict its own. (The list itself, OrdersMenu, is the game's: LandStrikeWiringTests' way, FrontTargetTests.)
    public static void ThePlainRailListReadsTheOrder() => InWar(sim =>
    {
        AdmiraltyOrder order = Site(sim, LandTargetKind.RailJunction);
        Assert.True(sim.Admiralty.RailOrderOn(Blue, order.SiteRailId) == null, "on offer: no mark");
        Accept(sim, order);
        Assert.True(sim.Admiralty.RunningSites(Blue).Count == 0 && sim.Admiralty.RailOrderOn(Blue, order.SiteRailId) == order, "a row of the rail list only");
        var (verdict, line, enough) = sim.Admiralty.StrikeVerdict(order, 560, false, 2, 0);
        Assert.True(enough && verdict == "This load would finish it" && line == $"{order.Title}: 560 warhead weight, if all get through; it needs one strike of 200 or more. The cut is 24 to 48 hours.", line);
    });
}
