using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Map;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework G7) The six screens of the land strike order, over the test world and the real view models: the offer's card and
// its briefing (a base, a land site, Career), the marks on the campaign map (a site's only while its order runs, its symbol kept with the order areas off), the MISSION panel's list and verdict in their
// words (the panel itself, and OrdersMenu, are the game's: what they read is here), the strike report and the Fronts window, the planner's live Land strike tile and the landing's Strike first.
internal static class LandStrikeScreensTests
{
    private sealed class Pictures : IAdmiraltyPictures, IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public readonly List<string> Alerts = new List<string>();
        public ImageSource Portrait(string file) => null;
        public ImageSource PlayerPortrait(CampaignState state) => null;
        public ImageSource Insignia(string path) => null;
        public ImageSource Flag(string nation) => nation == null ? null : _image;
        public ImageSource Chart(byte[] mask, int width, int height) => _image;
        public void Alert(string message) => Alerts.Add(message);
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => null;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private const string Blue = "blue";

    private static Func<string, LoadoutSpec[]> Loads => ini => ini == "usaf_b-52g" || ini == "a6e"
        ? new[] { new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 } }
        : new LoadoutSpec[0];

    // The test world (no SAM site, nothing at sea, Shanghai a depot with Dachang beside it: one place), the staff quiet; `test` run with the strike loads.
    private static void InWorld(Action<CampaignSim> test)
    {
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            CampaignSim sim = TestWorld.NewSim(campaign =>
            {
                campaign.ground.airDefence.Clear();
                campaign.Base("shanghai").depot = true;
                campaign.Base("dachang").port = "shanghai";
            });
            sim.State.TaskForces.RemoveAll(t => t.AtSea);
            sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
            sim.State.NextOperation = sim.State.Now.AddDays(30);
            sim.Lanes.Update();
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    private static NavGrid _nav;

    // The real map with its land war, for the land sites (no SAM site, no war plan), the staff quiet.
    private static void InWar(Action<CampaignSim> test)
    {
        FixedCatalog.ExtraLoadouts = Loads;
        try
        {
            CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
            definition.warPlan = new List<WarPlanEntry>();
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

    private static AdmiraltyOrder Site(CampaignSim sim, LandTargetKind kind)
    {
        LandSitePlace site = sim.Admiralty.SitesFor(Blue, kind).First();
        return sim.Admiralty.OfferSite(Blue, site, $"Serves the {site.FrontId} front", "It serves the front.");
    }

    private static void Accept(CampaignSim sim, AdmiraltyOrder order)
    {
        if (order.Status == OrderStatus.Offered)
            Assert.True(sim.Admiralty.Accept(order) == null, "(accepted)");
        Assert.True(order.Status == OrderStatus.Active, "(under way)");
    }

    // ---- 1 and 2: the offer and its briefing ----

    public static void TheStrikeOfferReadsAsDesigned() => InWorld(sim =>
    {
        BaseDefinition dachang = sim.State.Definition.Base("dachang");
        AdmiraltyOrder order = sim.Admiralty.OfferStrike(Blue, dachang, "War plan objective: Shanghai", "Shanghai is the war plan's next objective, and Dachang covers it.");
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Tag == "STRIKE" && card.Title == $"Strike {dachang.name}" && card.Situation == "Airfield · up to 5 days" && card.Chips.SequenceEqual(new[] { "War plan objective: Shanghai" }),
                    $"the card: {card.Tag}, {card.Title}, {card.Situation}, {string.Join("|", card.Chips)}");
        Assert.True(card.Reward == $"+{order.RewardRenown} renown · +{order.RewardPoints} pts", card.Reward);
        card.SelectCommand.Execute(null);
        OrderBrief b = model.Brief;
        Assert.True(b.ChartCaption == "Target of the order" && b.Kind.StartsWith("STRIKE · from ") && b.Text == order.Briefing && b.Text.Contains("within 5 days. The order is done the moment"), $"the head: {b.ChartCaption} / {b.Kind} / {b.Text}");
        Assert.True(b.WhyVisibility == Visibility.Visible && b.Why == order.StrikeWhy && b.EffectVisibility == Visibility.Collapsed, "why it is offered, no effect line for a base");
        Assert.True(b.HowVisibility == Visibility.Visible && b.How == Admiralty.StrikeHow && b.HowNote == Admiralty.StrikeHowNote(false), "how to fly it");
        Assert.True(b.ReachVisibility == Visibility.Visible && (b.Reach.Count > 0 || b.ReachNoteVisibility == Visibility.Visible), "who can reach it, or the line that says none");
        Assert.True(b.Facts.Select(f => f.Label).SequenceEqual(new[] { "DEADLINE", "REWARD", "IF FAILED", "OFFER OPEN UNTIL", "IF DECLINED", "DEFENCES" }), string.Join(", ", b.Facts.Select(f => f.Label)));
        Assert.True(Fact(model, "DEFENCES") == sim.Admiralty.StrikeDefences(order), Fact(model, "DEFENCES"));
        // Under way: the progress fact in place of the offer's, the reason gone.
        model.Brief.AcceptCommand.Execute(null);
        Ticks(model);
        Assert.True(order.Status == OrderStatus.Active && b.Facts.Select(f => f.Label).SequenceEqual(new[] { "DEADLINE", "REWARD", "IF FAILED", "ACCEPTED", "PROGRESS", "DEFENCES" }) && Fact(model, "PROGRESS") == "No strike yet",
                    $"{string.Join(", ", b.Facts.Select(f => f.Label))}: {Fact(model, "PROGRESS")}");
        Assert.True(b.WhyVisibility == Visibility.Collapsed && b.HowVisibility == Visibility.Visible, "under way: no reason, how still");
        Assert.True(model.UnderWay.Single(c => c.Order == order).BarVisibility == Visibility.Visible, "an airfield's bar");
        // Who can reach it weighed as it is opened, not each minute the briefing is told again.
        int builds = model.Builds;
        sim.State.Now = sim.State.Now.AddSeconds(90);
        Ticks(model, 1);
        Assert.True(model.LastBuilt != "who can reach it" || model.Builds == builds, $"(a new minute: {model.LastBuilt})");
    });

    public static void TheNavalMessageHasItsOwnMissionAndIntent() => InWorld(sim =>
    {
        BaseDefinition dachang = sim.State.Definition.Base("dachang");
        AdmiraltyOrder order = sim.Admiralty.OfferStrike(Blue, dachang, null, "Shanghai is the war plan's next objective, and Dachang covers it.");
        // (A war with a story: the shared lines on the war so far stay out of a strike's SITUATION, its three lines.)
        sim.State.Reports.Add(new BattleReport { PlayerSideId = Blue, Where = "off Sasebo", At = sim.State.Now });
        Briefing paper = OrderBriefing.Of(sim, order);
        List<string> Lines(string title) => paper.Sections.Single(s => s.Title == title).Lines.ToList();
        Assert.True(Lines("SITUATION").Count <= 3 && Lines("SITUATION").All(l => !l.Contains("action") && !l.Contains("off Sasebo")), string.Join(" | ", Lines("SITUATION")));
        // (The replenishment line in its set words, whichever voice the order's id draws.)
        int id = order.Id;
        for (order.Id = 1; order.Id <= 12; order.Id++)
        {
            string line = OrderBriefing.Of(sim, order).Sections.Single(s => s.Title == "ADMINISTRATION").Lines.First(l => l.Contains("harbour") || l.StartsWith("Replenishment: "));
            Assert.True(line.StartsWith("Replenishment: ") && !line.Contains("harbour"), line);
        }
        order.Id = id;
        Assert.True(Lines("MISSION")[0].StartsWith($"Put the runway at {dachang.name} out for 24 hours or more within 5 days. The order is done the moment a strike made after you accept it does that"), Lines("MISSION")[0]);
        Assert.True(Lines("MISSION")[1].StartsWith("Commander's intent: ") && !Lines("MISSION")[1].Contains("brought to battle"), Lines("MISSION")[1]);
        Assert.True(Lines("SITUATION")[1] == order.StrikeWhy, Lines("SITUATION")[1]);
        Assert.True(Lines("EXECUTION").Contains(Admiralty.StrikeHow) && Lines("EXECUTION").Any(l => l.StartsWith("Within reach:")), "what can reach it and how");
        Assert.True(Lines("ADMINISTRATION")[0] == $"Carried out: +{order.RewardPoints} points, +{order.RewardRenown} renown. Failed: -{order.PenaltyRenown} renown.", Lines("ADMINISTRATION")[0]);
    });

    public static void ADepotOrPortUnderWayHasNoBar() => InWorld(sim =>
    {
        BaseDefinition shanghai = sim.State.Definition.Base("shanghai");
        AdmiraltyOrder order = sim.Admiralty.OfferStrike(Blue, shanghai, null, null);
        Accept(sim, order);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.UnderWay.Single(c => c.Order == order);
        Assert.True(card.BarVisibility == Visibility.Collapsed && card.Phase == "No strike of 200 yet", $"{card.BarVisibility}: {card.Phase}");
        order.StrikeLanded = true;
        order.StrikeWeight = 128;
        order.Progress = 128;
        Ticks(model);
        Assert.True(card.Phase == "No strike of 200 yet; the last landed 128", card.Phase);
    });

    public static void ALandSiteBriefingSaysWhatAHitDoes() => InWar(sim =>
    {
        AdmiraltyOrder order = Site(sim, LandTargetKind.FuelFarm);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        OrderCard card = model.Offers.Single(c => c.Order == order);
        Assert.True(card.Tag == "STRIKE" && card.Title == $"Strike {order.SiteName}" && card.Situation == "Fuel farm · up to 5 days", card.Situation);
        card.SelectCommand.Execute(null);
        OrderBrief b = model.Brief;
        Assert.True(b.EffectVisibility == Visibility.Visible && b.Effect == order.SiteEffect && b.Text.StartsWith($"Land one strike of 200 or more on {order.SiteName} within 5 days") && b.Text.Contains("only while this order runs"), b.Text);
        Assert.True(Fact(model, "DEFENCES") == "never seen", "a site's SAM cover may come from a far base");
        Accept(sim, order);
        Ticks(model);
        Assert.True(model.UnderWay.Single(c => c.Order == order).BarVisibility == Visibility.Collapsed, "no bar for a land site");
    });

    // ---- 3: the campaign map ----

    public static void EveryGlyphIsGeometry()
    {
        foreach (LandTargetKind kind in LandSites.Kinds)
            Assert.True(!string.IsNullOrEmpty(LandSites.Glyph(kind)) && Geometry.Parse(LandSites.Glyph(kind)) != null, $"{kind}'s symbol");
    }

    public static void TheMarksFollowTheOrder() => InWar(sim =>
    {
        Admiralty admiralty = sim.Admiralty;
        AdmiraltyOrder order = Site(sim, LandTargetKind.Factory);
        AdmiraltyMarks marks = AdmiraltyMarks.Of(admiralty, 0, areasOn: true);
        Assert.True(marks.Sites.Count == 0 && marks.Areas.All(m => m.Order != order), "on offer: nowhere on the map");
        Accept(sim, order);
        marks = AdmiraltyMarks.Of(admiralty, 0, areasOn: true);
        AreaMark ring = marks.Areas.Single(m => m.Order == order);
        Assert.True(marks.Sites.Single() == order && ring.Colour.Equals(AdmiraltyMarks.Offensive) && ring.Title == $"Strike {order.SiteName}" && ring.Progress == "No strike of 200 yet", $"running: {ring.Progress}");
        // The option off: the ring and title go, the symbol and name stay (nothing else says the site is there).
        marks = AdmiraltyMarks.Of(admiralty, 0, areasOn: false);
        Assert.True(marks.Areas.Count == 0 && marks.Sites.Single() == order, "order areas off");
        // Over: gone.
        order.Status = OrderStatus.Completed;
        marks = AdmiraltyMarks.Of(admiralty, 0, areasOn: true);
        Assert.True(marks.Sites.Count == 0 && marks.Areas.All(m => m.Order != order), "ended: gone");
    });

    public static void ABaseStrikeShowsItsProgressOnTheMap() => InWorld(sim =>
    {
        AdmiraltyOrder order = sim.Admiralty.OfferStrike(Blue, sim.State.Definition.Base("dachang"), null, null);
        Assert.True(AdmiraltyMarks.Of(sim.Admiralty, 0, true).Areas.Single(m => m.Order == order).Progress == null, "on offer: no progress line");
        Accept(sim, order);
        AreaMark mark = AdmiraltyMarks.Of(sim.Admiralty, order.Id, true).Areas.Single(m => m.Order == order);
        Assert.True(mark.Strong && mark.Progress == "No strike yet" && AdmiraltyMarks.Of(sim.Admiralty, 0, true).Sites.Count == 0, $"{mark.Progress}");
        // (The layer's signature carries this text, so the plate on the map is redrawn when it changes.)
        string before = mark.Progress;
        order.StrikeLanded = true;
        order.StrikeWeight = 128;
        Assert.True(mark.Progress != before && mark.Progress.Contains("128"), mark.Progress);
    });

    // ---- 4: the MISSION panel's list and verdict ----

    public static void TheOrderedTargetIsAlwaysListed()
    {
        var nearest = Enumerable.Range(1, 8).ToList();
        Assert.True(Admiralty.OrderedFirst(new[] { 12 }, nearest, 8).SequenceEqual(new[] { 12, 1, 2, 3, 4, 5, 6, 7 }), "beyond the 8 nearest: first, and the list still 8");
        Assert.True(Admiralty.OrderedFirst(new[] { 3 }, nearest, 8).SequenceEqual(new[] { 3, 1, 2, 4, 5, 6, 7, 8 }), "among them: first, once");
        Assert.True(Admiralty.OrderedFirst(new int[0], nearest, 7).SequenceEqual(new[] { 1, 2, 3, 4, 5, 6, 7 }), "a land site's row takes a place");
    }

    // The same over real bases, as both MISSION lists make it: the base an order names, from beyond the nearest, first; a port with its field beside it stands for the field.
    public static void TheOrderedBaseIsListedFromBeyondTheNearest() => InWorld(sim =>
    {
        CampaignState state = sim.State;
        var from = new GeoPoint(30, 125);
        List<BaseDefinition> enemy = state.Definition.bases.Where(b => state.OwnerOf(b.id) != null && state.OwnerOf(b.id) != Blue && state.Definition.ColocatedPort(b) == null)
            .OrderBy(b => GeoPoint.DistanceNm(state.Position(b), from)).ToList();
        Assert.True(enemy.Count >= 2, $"(enemy bases to list: {enemy.Count})");
        BaseDefinition farthest = enemy.Last();
        List<BaseDefinition> nearest = enemy.Take(1).ToList();
        AdmiraltyOrder order = sim.Admiralty.OfferStrike(Blue, farthest, null, null);
        Accept(sim, order);
        List<BaseDefinition> list = Admiralty.OrderedFirst(enemy.Where(b => sim.Admiralty.StrikeOrderOn(Blue, b) != null), nearest, 8);
        Assert.True(list[0] == farthest && list.Count == 2 && list[1] == nearest[0], string.Join(", ", list.Select(b => b.name)));
    });

    public static void TheRowNamesThePlaceTheOrderTheField() => InWorld(sim =>
    {
        CampaignState state = sim.State;
        BaseDefinition dachang = state.Definition.Base("dachang"), shanghai = state.Definition.Base("shanghai");
        AdmiraltyOrder order = sim.Admiralty.OfferStrike(Blue, dachang, null, null);
        Assert.True(sim.Admiralty.StrikeOrderOn(Blue, shanghai) == null, "on offer: no mark");
        Accept(sim, order);
        Assert.True(sim.Admiralty.StrikeOrderOn(Blue, shanghai) == order && sim.Admiralty.StrikeOrderOn(Blue, dachang) == order, "the row is the port, the order names the field");
        Assert.True(sim.Admiralty.StrikeOrderOn(Blue, state.Definition.Base("kadena")) == null, "another place");
    });

    public static void TheVerdictsReadAsDesigned() => InWorld(sim =>
    {
        Admiralty admiralty = sim.Admiralty;
        CampaignState state = sim.State;
        AdmiraltyOrder field = admiralty.OfferStrike(Blue, state.Definition.Base("dachang"), null, null);
        string name = state.Definition.Base("dachang").name, port = state.Definition.bases.First(b => b.id != "shanghai" && b.id != "dachang" && b.kind != BaseKind.AirBase && state.OwnerOf(b.id) != Blue && !state.IsDepot(b)).id;
        int windows = state.StrikesTaken.Count;
        var (verdict, line, enough) = admiralty.StrikeVerdict(field, 860, false, 2, 0);
        Assert.True(enough && verdict == "This load would finish it" && line == $"Strike {name}: 860 warhead weight, if all get through, puts the runway out about 41 h. It needs 24 h or more.", line);
        Assert.True(state.StrikesTaken.Count == windows, "a look at the preview opens no strike window");
        (verdict, line, enough) = admiralty.StrikeVerdict(field, 280, false, 1, 0);
        Assert.True(!enough && verdict == "This load would not finish it" && line == $"Strike {name}: 280 warhead weight, if it gets through, puts the runway out about 13 h. It needs 24 h or more; another strike within a day adds to it.", line);
        // A load just short never reads as the hours it needs.
        double justShort = BaseStrikes.WeightForRunway(23.6);
        (verdict, line, enough) = admiralty.StrikeVerdict(field, justShort, false, 2, 0);
        Assert.True(!enough && line.Contains("puts the runway out about 23 h. It needs 24 h or more;"), line);
        // (Hours from 0 by weight: 24 h takes 500 now, so eight Tomahawks, not four.)
        (verdict, line, enough) = admiralty.StrikeVerdict(field, 512, true, 0, 8);
        Assert.True(enough && verdict == "This salvo would finish it" && line == $"Strike {name}: 512 warhead weight, if all get through, puts the runway out about 25 h. It needs 24 h or more.", line);
        AdmiraltyOrder dock = admiralty.OfferStrike(Blue, state.Definition.Base(port), null, null);
        (verdict, line, enough) = admiralty.StrikeVerdict(dock, 128, true, 0, 4);
        Assert.True(!enough && verdict == "This salvo would not count" && line == $"Strike the port of {state.Definition.Base(port).name}: 128 warhead weight if all get through. A port needs one strike of 200 or more: fire 4.", line);
    });

    public static void ASitesVerdictSaysWhatAHitDoes() => InWar(sim =>
    {
        AdmiraltyOrder site = Site(sim, LandTargetKind.FuelFarm);
        var (verdict, line, enough) = sim.Admiralty.StrikeVerdict(site, 256, true, 0, 4);
        Assert.True(enough && verdict == "This salvo would finish it" && line == $"Strike {site.SiteName}: 256 warhead weight if all get through; it needs one strike of 200 or more. {site.SiteEffect}", line);
        Assert.True(sim.Admiralty.StrikeVerdict(site, 128, false, 2, 0).Verdict == "This load would be too light", "a light load on a site");
        Assert.True(LandSites.PreviewWhere(site) == $"{site.SiteName} ({site.SiteType})", "its Where");
        Assert.True(sim.Admiralty.RunningSites(Blue).Count == 0, "on offer: not in the strike list");
        Accept(sim, site);
        Assert.True(sim.Admiralty.RunningSites(Blue).Single() == site, "running: in the strike list");
    });

    public static void TheSalvoAndLoadAreWeighed() => InWorld(sim =>
    {
        CampaignState state = sim.State;
        var at = new GeoPoint(30, 125);
        TaskForce group = state.TaskForces.First(t => t.SideId == Blue && t.Ships.Count > 0);
        group.PortId = null;
        group.Convoy = null;
        group.Position = new GeoPoint(29, 124);
        foreach (Hull ship in group.Ships)
            ship.Ammo.Clear();
        group.Ships[0].Ammo["tlam"] = 8;
        double one = sim.Strikes.SalvoWeight(group, at, 1);
        Assert.True(one > 0 && sim.Strikes.SalvoWeight(group, at, 2) == 2 * one, $"salvos add up: {one}");
        Assert.True(one * BaseStrikes.DefaultSalvo < DepotStrikes.MinWeight, $"the default salvo of 2 is under {DepotStrikes.MinWeight}: {one * 2}");
        int need = sim.Strikes.SalvoFor(group, at, DepotStrikes.MinWeight);
        Assert.True(need > BaseStrikes.DefaultSalvo && need * one >= DepotStrikes.MinWeight && (need - 1) * one < DepotStrikes.MinWeight, $"the fewest that would do: {need}");
        Assert.True(sim.Strikes.SalvoFor(group, at, 1e6) == 0, "none would do");
        // WHO CAN REACH IT says "8 Tomahawks", the order's own word, and the game's name for any other missile.
        Assert.True(sim.Admiralty.StrikeReachOf(Blue, at).Forces.Single(f => f.Missiles > 0 && f.From == group.Name).What.EndsWith(": 8 Tomahawks"), sim.Admiralty.StrikeReachOf(Blue, at).Forces.First(f => f.Missiles > 0).What);
        Assert.True(sim.Strikes.MissileWord("tlam", 1) == "Tomahawk" && sim.Strikes.MissileWord("sam", 8) == "sam", "one Tomahawk; another missile's own name");
        var flight = new Flight { Weapons = { ["bomb"] = 4, ["no such weapon"] = 3 } };
        Assert.True(sim.Strikes.LoadWeight(flight) > 0, "a flight's load, its weapons for targets ashore");
    });

    public static void TheMissionHashTellsOneSiteFromAnother()
    {
        MethodInfo hash = typeof(FleetViewModel).GetMethod("MissionHash", BindingFlags.NonPublic | BindingFlags.Instance);
        var model = (FleetViewModel)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(FleetViewModel));
        typeof(FleetViewModel).GetField("_sim", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(model, TestWorld.NewSim());
        long Of(int order) => (long)hash.Invoke(model, new object[] { new GroupMission { Kind = MissionKind.StrikeSite, SiteOrderId = order } });
        Assert.True(Of(1) != Of(2), "SiteOrderId is part of it, as Kit/Signature");
    }

    // ---- 5: the report and the Fronts window ----

    public static void TheFrontsWindowSaysWhatRuns()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        DateTime until = sim.State.Now.AddMinutes(90);
        while (sim.State.Now < until)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            sim.Advance(sim.State.Now.AddMinutes(5));
        }
        var model = new FrontsViewModel(sim, new Pictures(), g => { }, (a, b) => { });
        model.Refresh();
        FrontRowView row = model.Rows.First(r => !r.Entry.Beach);
        Assert.True(row.StrikeLinesVisibility == Visibility.Collapsed && !model.Header.Context.Contains("running"), "none running");
        string enemy = sim.State.Definition.sides.First(s => s.id != sim.State.PlayerSideId).id;
        var effect = new LandSiteEffect { Kind = LandTargetKind.TrainingFacility, SideId = enemy, FrontId = row.Entry.FrontId, Until = sim.State.Now.AddHours(30), Line = "Taipei Training Centre hit: land replacements here halved until 18 Jun." };
        sim.State.LandSiteEffects.Add(effect);
        model.Refresh();
        row = model.Rows.First(r => r.Entry.FrontId == effect.FrontId && !r.Entry.Beach);
        Assert.True(row.StrikeLines.SequenceEqual(new[] { effect.Line }) && row.StrikeLinesVisibility == Visibility.Visible, "its line in the front's row");
        row.SelectCommand.Execute(null);
        model.Refresh();
        Assert.True(model.Detail.StrikeLines.SequenceEqual(new[] { effect.Line }) && model.Detail.StrikeLinesVisibility == Visibility.Visible, "and under STRIKE EFFECTS");
        Assert.True(model.Header.Context.EndsWith(" · 1 strike effect running"), model.Header.Context);
        sim.State.LandSiteEffects.Add(new LandSiteEffect { Kind = LandTargetKind.CorpsHeadquarters, SideId = enemy, FrontId = row.Entry.FrontId, Until = sim.State.Now.AddHours(10), Line = "PLA 29th Army HQ hit: the 29th Army at 60 % organisation." });
        model.Refresh();
        Assert.True(model.Header.Context.EndsWith(" · 2 strike effects running") && row.StrikeLines.Count == 2, model.Header.Context);
        // An idle tick reads them and builds nothing.
        int builds = model.Builds;
        model.Refresh();
        Assert.True(model.Builds == builds, "an idle tick");
        // Over by the clock, not by a change of the state.
        foreach (LandSiteEffect e in sim.State.LandSiteEffects)
            e.Until = sim.State.Now.AddSeconds(-1);
        model.Refresh();
        Assert.True(row.StrikeLinesVisibility == Visibility.Collapsed && model.Detail.StrikeLinesVisibility == Visibility.Collapsed && !model.Header.Context.Contains("running"), "gone when it ends");
    }

    // A B-52 over the site with so many bombs aboard, not yet sent (the Core tests' Over).
    private static Flight Over(CampaignSim sim, AdmiraltyOrder order, int bombs)
    {
        Squadron squadron = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        Airframe airframe = squadron.Airframes.First(a => a.Status == AirframeStatus.Ready);
        airframe.Status = AirframeStatus.Airborne;
        var flight = new Flight
        {
            Id = sim.State.NextId(), Name = "Buff 1", SideId = squadron.SideId, Nation = "US", SquadronId = squadron.Id, UnitIni = airframe.UnitIni,
            LoadoutName = "StrikeHeavy", Position = GeoPoint.Offset(order.Area, 90, 3), SpeedKnots = 450, FuelNm = 9000, MaxFuelNm = 9000,
        };
        flight.Airframes.Add(airframe);
        flight.Weapons["bomb"] = bombs;
        sim.State.Flights.Add(flight);
        return flight;
    }

    // ((Rework G) In Career a strike on a land site's report has POINTS and WAR WILL only: such a strike earns no medal.)
    public static void ACareerSiteStrikeReportHasPointsAndWarWillOnly() => InWar(sim =>
    {
        AdmiraltyOrder order = Site(sim, LandTargetKind.Ministry);
        Accept(sim, order);
        Assert.True(sim.Missions.StrikeSite(Over(sim, order, 12), order.Id) == null && order.Status == OrderStatus.Completed, $"(struck: {order.Status})");
        BattleReport report = sim.State.Reports.Last();
        sim.State.Mode = CampaignMode.Career;
        var pictures = new ReportPictures();
        var model = new BattleReportViewModel(sim, pictures, pictures, report, null, () => { }, () => (1824, 900));
        Assert.True(model.Header.Kpis.Select(k => k.Key).SequenceEqual(new[] { "POINTS", "", "WAR WILL", "", "" }), string.Join(", ", model.Header.Kpis.Select(k => k.Key)));
        Assert.True(model.Header[0].Value == $"+{report.Player.Points}" && model.Header[0].Sub == "the strike" && model.Header[2].Value == "−3" && model.Header[2].Sub == "theirs", $"{model.Header[0].Value} / {model.Header[2].Value}");
        Assert.True(model.Effects == report.StrikeFoot && model.EarnedTip.IndexOf("renown", System.StringComparison.OrdinalIgnoreCase) < 0, model.EarnedTip);
    });

    // The report Core writes for a real strike, read as the window does: its two sentences and nothing else in the columns, war will only for the ministry.
    public static void TheSiteStrikeReportReadsAsDesigned()
    {
        foreach (var (kind, will, whose) in new[] { (LandTargetKind.Ministry, "−3", "theirs"), (LandTargetKind.Factory, "0", "unchanged") })
            InWar(sim =>
            {
                AdmiraltyOrder order = Site(sim, kind);
                Accept(sim, order);
                Assert.True(sim.Missions.StrikeSite(Over(sim, order, 12), order.Id) == null && order.Status == OrderStatus.Completed, $"(struck: {order.Status})");
                BattleReport report = sim.State.Reports.Last();
                Assert.True(report.SiteStrike && report.Player.Present.Count > 0 && report.Enemy.Present.Count == 0, "(a strike on a site, ours listed as in it)");
                // (What a site's SAM cover from a far base puts in the report, here with the SAM sites cleared for a sure hit: it must not read as though they stood there.)
                report.Enemy.Present.Add("Chinhae SAM sites: 2 land units");
                var pictures = new ReportPictures();
                var model = new BattleReportViewModel(sim, pictures, pictures, report, null, () => { }, () => (1824, 900));
                Assert.True(model.Outcome == $"AIR STRIKE ON {order.SiteName.ToUpperInvariant()}", model.Outcome);
                Assert.True(model.Header.Context.Contains("settled over the target, no battle"), model.Header.Context);
                Assert.True(model.Notices.Single().Text == LandSites.Notice(order) && model.Notices.Single().Tone == "Warn", "the notice sentence");
                Assert.True(model.SiteNote == "No units lost. The line above is what the strike did." && model.SiteNoteVisibility == Visibility.Visible && model.NoSiteNoteVisibility == Visibility.Collapsed, "the Theirs column");
                Assert.True(model.OurHead == "Ours" && model.EnemyHead == "Theirs" && model.OurNoLoss == "Nothing lost.", "the columns' heads");
                Assert.True(model.OurPresent == "" && model.EnemyPresent == "" && model.OurPresentVisibility == Visibility.Collapsed && model.EnemyPresentVisibility == Visibility.Collapsed, $"no \"In it:\" line: {model.OurPresent} / {model.EnemyPresent}");
                Assert.True(model.OurSection == "" && model.EnemySection == "", $"no figures at the heads: {model.OurSection} / {model.EnemySection}");
                Assert.True(model.Effects == report.StrikeFoot && report.StrikeFoot.Contains("warhead weight on target"), model.Effects);
                Assert.True(model.Header[0].Value == $"+{report.Player.Points}" && model.Header[0].Sub == "the strike" && model.Header[1].Value == $"+{report.Player.Renown}" && model.Header[1].Sub == "the strike", "the strike's own figures");
                Assert.True(model.WarWillShown && model.Header[2].Value == will && model.Header[2].Sub == whose, $"war will: {model.WarWillShown}, {model.Header[2].Value} {model.Header[2].Sub}");
                // Nothing else in the columns or under them: no reason line, no "no value lost", no kills or moments, the notice marked for its band.
                Assert.True(model.Balance == "" && model.BalanceLineVisibility == Visibility.Collapsed && model.BalanceVisibility == Visibility.Collapsed, $"under the columns: {model.Balance}");
                Assert.True(model.ReasonVisibility == Visibility.Collapsed && model.EnemyFogVisibility == Visibility.Collapsed && model.KillsVisibility == Visibility.Collapsed && model.KeyMomentsVisibility == Visibility.Collapsed, "nothing else");
                Assert.True(model.SiteStrike && model.Notices.Single().Site && BattleReportViewModel.WindowTitle(report) == "Air strike", BattleReportViewModel.WindowTitle(report));
                report.MissileStrike = true;
                Assert.True(BattleReportViewModel.WindowTitle(report) == "Missile strike", "a salvo's caption, as its banner");
                report.MissileStrike = false;
                // (Raiders lost over it are value lost: the balance is back.)
                report.Player.ValueLost = 50;
                var costly = new BattleReportViewModel(sim, pictures, pictures, report, null, () => { }, () => (1824, 900));
                Assert.True(costly.Balance == "Value lost: ours 50 · theirs 0" && costly.BalanceLineVisibility == Visibility.Visible, costly.Balance);
                report.Player.ValueLost = 0;
            });
    }

    // A strike on a base keeps today's report: the extras go only where there is no unit to count.
    public static void ABaseStrikeReportKeepsItsFigures() => InWar(sim =>
    {
        BattleReport report = ABaseStrike(sim);
        var pictures = new ReportPictures();
        var model = new BattleReportViewModel(sim, pictures, pictures, report, null, () => { }, () => (1824, 900));
        Assert.True(model.OurPresent == "In it: Viper 1: 2 aircraft" && model.EnemyPresent == "In it: Kadena SAM sites: 2 land units" && model.OurSection.Length > 0 && model.EnemySection.Length > 0, $"{model.OurPresent} / {model.EnemyPresent} / {model.OurSection}");
        Assert.True(model.Balance == "No value lost on either side" && model.BalanceLineVisibility == Visibility.Visible && !model.SiteStrike && model.Notices.All(n => !n.Site) && BattleReportViewModel.WindowTitle(report) == "Battle · report", model.Balance);
    });

    private static BattleReport ABaseStrike(CampaignSim sim)
    {
        var report = new BattleReport { PlayerSideId = Blue, Where = "Kadena AB (air strike)", At = sim.State.Now, AutoResolved = true, StrikeOn = "Kadena AB", Striker = Blue, Strike = "Air strike on Kadena AB: the runway out for 12 h." };
        report.Sides[Blue] = new SideResult { SideId = Blue, Present = { "Viper 1: 2 aircraft" } };
        report.Sides["red"] = new SideResult { SideId = "red", Present = { "Kadena SAM sites: 2 land units" } };
        return report;
    }

    // The real window at its real bounds. (The tests' Noesis has no theme: the two brushes the window is checked against, at the game's values; a key the mod's GameTheme does not have fails the test.)
    private static FrameworkElement ReportLaidOut(BattleReportViewModel model, double width, double height, string where)
    {
        string ui = Path.Combine(typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        var root = (FrameworkElement)GUI.ParseXaml(XamlInclude.Expand(Read("BattleReport.xaml"), Read));
        string theme = Read("GameTheme.cs");
        foreach (var (key, colour) in new[] { ("Brush.Window.BackgroundDark", "ContrastGrey"), ("Brush.Foreground.Highlight", "HighlightWhite") })
        {
            Assert.True(theme.Contains($"[\"{key}\"] = {colour}"), $"(the theme's {key})");
            root.Resources[key] = new SolidColorBrush(colour == "ContrastGrey" ? Color.FromArgb(255, 0x24, 0x26, 0x29) : Color.FromArgb(255, 0xd7, 0xd7, 0xd7));
        }
        root.DataContext = model;
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        Layout.Settle(view, root, ref time);
        Layout.Check(root, where);
        return root;
    }

    // (As text: a colour read from XAML and one made in code differ in their last float digit.)
    private static string Ink(Brush brush) => ((SolidColorBrush)brush).Color.ToString();

    // The screen's statement, in the window as drawn: the notice on its band (the strained edge, white at 15, whole), the heads plain, banner over sides over context, and in the Losses tab nothing
    // but the notice and the two sentences. A strike on a base keeps its row of the notices and its heads in the sides' colours.
    public static void TheSiteStrikeReportLaysOut() => InWar(sim =>
    {
        const string Band = "#FF242629", Plain = "#FFD7D7D7", White = "#FFFFFFFF", Strained = "#FFD8A03A";
        AdmiraltyOrder order = Site(sim, LandTargetKind.Ministry);
        Accept(sim, order);
        Assert.True(sim.Missions.StrikeSite(Over(sim, order, 12), order.Id) == null, "(struck)");
        BattleReport report = sim.State.Reports.Last();
        var pictures = new ReportPictures();
        foreach (var (width, height) in Layout.WindowSizes)
        {
            string where = $"the site's report at {width} x {height}";
            var model = new BattleReportViewModel(sim, pictures, pictures, report, null, () => { }, () => (width, height));
            FrameworkElement root = ReportLaidOut(model, width, height, where);
            List<TextBlock> body = Layout.Descendants((ScrollViewer)root.FindName("LossesScroll")).OfType<TextBlock>().Where(t => Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
            Assert.True(body.Select(t => t.Text).SequenceEqual(new[] { LandSites.Notice(order), "Ours", "Nothing lost.", "Theirs", LandSites.TheirsLine }), $"{where}: {string.Join(" | ", body.Select(t => t.Text))}");
            TextBlock notice = body[0];
            Assert.True(notice.FontSize == 15 && Ink(notice.Foreground) == White && notice.TextWrapping == TextWrapping.Wrap && notice.TextTrimming == TextTrimming.None, $"{where}: the notice {notice.FontSize}, {Ink(notice.Foreground)}");
            Assert.True(Math.Abs(notice.Margin.Left - 12) < 0.01 && Math.Abs(notice.Margin.Top - 9) < 0.01 && Math.Abs(notice.Margin.Right - 12) < 0.01 && Math.Abs(notice.Margin.Bottom - 9) < 0.01, $"{where}: its padding");
            var band = (Grid)VisualTreeHelper.GetParent(notice);
            var edge = (Border)VisualTreeHelper.GetChild(band, 0);
            Assert.True(Ink(band.Background) == Band && Ink(edge.Background) == Strained && Math.Abs(edge.ActualWidth - 3) < 0.5, $"{where}: the band {Ink(band.Background)}, its edge {Ink(edge.Background)} {edge.ActualWidth}");
            Assert.True(Ink(body[1].Foreground) == Plain && Ink(body[3].Foreground) == Plain && body[1].FontSize == 14, $"{where}: the heads {Ink(body[1].Foreground)}, {Ink(body[3].Foreground)}");
            double Top(FrameworkElement e) => e.TranslatePoint(new Point(0, 0), root).Y;
            TextBlock Shown(string text) => Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == text && Layout.Shown(t));
            TextBlock banner = Shown(model.Outcome), sides = Shown(model.EnemyName), context = Shown(model.Context);
            Assert.True(Top(banner) + banner.ActualHeight <= Top(sides) && Top(sides) + sides.ActualHeight <= Top(context), $"{where}: banner {Top(banner):0}, sides {Top(sides):0}, context {Top(context):0}");
            Assert.True(sides.FontSize == 13 && Ink(sides.Foreground) == Plain, $"{where}: the sides {sides.FontSize}, {Ink(sides.Foreground)}");
        }
        foreach (var (width, height) in Layout.WindowSizes)
        {
            string where = $"a base strike's report at {width} x {height}";
            var model = new BattleReportViewModel(sim, pictures, pictures, ABaseStrike(sim), null, () => { }, () => (width, height));
            FrameworkElement root = ReportLaidOut(model, width, height, where);
            TextBlock Text(string text) => Layout.Descendants(root).OfType<TextBlock>().First(t => t.Text == text && Layout.Shown(t));
            TextBlock line = Text(model.Notices.Single().Text);
            Assert.True(line.FontSize == 12 && ((Grid)VisualTreeHelper.GetParent(line)).Background == null && Math.Abs(line.Margin.Left - 10) < 0.01, $"{where}: its notice, a plain row");
            Assert.True(Ink(Text("Our losses").Foreground) == "#FF277DCD" && Ink(Text("Their losses").Foreground) == "#FFD35B55", $"{where}: its heads {Ink(Text("Our losses").Foreground)}, {Ink(Text("Their losses").Foreground)}");
            Assert.True(Text("No value lost on either side") != null && Text(model.EnemyName).FontSize == 14, $"{where}: its balance line, its bold sides");
        }
        NothingLogged("the site's report");
    });

    private sealed class ReportPictures : IFleetPictures, IPaperPictures
    {
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => null;
        public ImageSource Flag(string nation) => null;
        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
        public ImageSource Paper() => null;
        public ImageSource Emblem(string navyId) => null;
        public ImageSource Chart(byte[] mask, int width, int height) => null;
        public object KindIcon(char kind, bool ours) => null;
    }

    // ---- 6: the planner ----

    private static void Open(AdmiraltyViewModel model, OperationTemplate type, bool opened = false)
    {
        if (!opened)
            model.PlanSwitch.Command.Execute(null);
        model.Planner.Types.Single(t => t.Template == type).Command.Execute(null);
    }

    public static void AForceOffTheChartComesInFromItsEdge()
    {
        (double x, double y) = AdmiraltyList.ChartEdge(100, 100, 100 + 2 * (AdmiraltyList.ChartWidth - 100), 100);
        Assert.True(Math.Abs(x - AdmiraltyList.ChartWidth) < 1e-6 && Math.Abs(y - 100) < 1e-6, $"east: {x}, {y}");
        (x, y) = AdmiraltyList.ChartEdge(100, 100, -100, -100);
        Assert.True(Math.Abs(x) < 1e-6 && Math.Abs(y) < 1e-6, $"north-west, the corner: {x}, {y}");
        (x, y) = AdmiraltyList.ChartEdge(100, 100, 150, 120);
        Assert.True(Math.Abs(x - 150) < 1e-6 && Math.Abs(y - 120) < 1e-6, $"on the chart, itself: {x}, {y}");
    }

    public static void LandStrikeIsALiveTile() => InWorld(sim =>
    {
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        Open(model, OperationTemplate.LandStrike);
        PlanCard card = model.Planner;
        PlanTypeTile tile = card.Types.Single(t => t.Template == OperationTemplate.LandStrike);
        Assert.True(tile.Name == "Land strike" && tile.Count == "1 phase" && tile.Enabled && tile.On && card.Coming.All(c => c.Name != "Land strike"), "the tile, live");
        Assert.True(card.TargetHead == "TARGET · airfields, ports and depots, nearest first, or click one on the chart" && card.TimeHead == "IN REACH" && card.PhasesHead == "PHASE" && card.ChartNote == " · click a base on the chart to choose it", card.TargetHead);
        Assert.True(card.Targets.Count > 0 && card.Targets.All(r => r.PlaceVisibility == Visibility.Collapsed && r.Target.Reach != null && r.InTime == r.Target.Reach.Counted && r.Note.Trim().Length > 0), "the rows: reach in aircraft and missiles, no Place on map");
        Assert.True(card.Phases.Single().PlaceVisibility == Visibility.Collapsed && card.Phases.Single().Title.StartsWith("Strike ") && card.Phases.Single().Range == "2.5–10 days · same pay", card.Phases.Single().Range);
        Assert.True(card.Phases.Single().Note.Contains("in reach: "), card.Phases.Single().Note);
        // The figures from the code: its phase's pay and the one-phase bonus.
        Assert.True(card.Reward == $"+{(40 + Admiralty.OnePhaseBonusRenown) * Admiralty.RewardMultiplier} renown · +{(50 + Admiralty.OnePhaseBonusPoints) * Admiralty.RewardMultiplier} points" && card.Reward.StartsWith("+120 renown"), card.Reward);
        Assert.True(card.IfFailed.StartsWith($"−{Admiralty.OnePhasePenaltyRenown} renown") && card.Deadline == "1 phase, up to 5 days in all", card.IfFailed);
        Assert.True(card.Summary == Admiralty.StrikePlanGoal(model.PlanningDraft.Target.StrikeKind, model.PlanningDraft.Target.Name), card.Summary);
        // Picked on the chart as in the list.
        Assert.True(card.ChartTargets.Count == card.Targets.Count && card.ChartTargets.Single(t => t.Selected).Name == card.Targets.Single(r => r.Selected).Name, "the targets on the chart, the one chosen marked");
        var pinned = card.ChartTargets.Select(t => (t.Name, t.Left, Centre: t.Top + t.ButtonHeight / 2)).OrderBy(p => p.Name).ToList();
        PlanChartTarget other = card.ChartTargets.Last(t => !t.Selected);
        other.SelectCommand.Execute(null);
        Assert.True(card.Targets.Single(r => r.Selected).Name == other.Name && card.ChartTargets.Single(t => t.Selected).Name == other.Name && model.PlanningDraft.Target.Name == other.Name, "a click on the chart chooses it");
        // The chart keeps its frame whichever target is chosen (round all of them and all that reach them).
        Assert.True(card.ChartTargets.Select(t => (t.Name, t.Left, Centre: t.Top + t.ButtonHeight / 2)).OrderBy(p => p.Name).SequenceEqual(pinned), "the pins stay where they were");
        Assert.True(card.ChartTargets.Last().Selected && card.ChartTargets.Last().HasName && !card.ChartTargets.Last().Pickable, "the chosen one on top, named, taking no click");
        int issued = sim.State.Operations.Count;
        card.IssueCommand.Execute(null);
        Assert.True(sim.State.Operations.Count == issued + 1 && sim.State.Operations.Last().Template == OperationTemplate.LandStrike && sim.State.Operations.Last().Status == OperationStatusOf(), "issued, under way at once");
        // Under way, its briefing is an order's: how to fly it, who can reach it, the defences.
        AdmiraltyOperation running = sim.State.Operations.Last();
        Ticks(model);
        model.UnderWay.Single(c => c.Operation == running).SelectCommand.Execute(null);
        Ticks(model);
        OrderBrief b = model.Brief;
        Assert.True(b.HowVisibility == Visibility.Visible && b.ReachVisibility == Visibility.Visible && b.ChartCaption == "Target of the order" && b.Facts.Any(f => f.Label == "DEFENCES"), $"{b.ChartCaption}: {string.Join(", ", b.Facts.Select(f => f.Label))}");
    });

    private static OrderStatus OperationStatusOf() => OrderStatus.Active;

    // ---- Laid out by the game's Noesis at its real bounds: nothing clipped, nothing logged ----

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(4))}");
    }

    private static string WindowXaml()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        return XamlInclude.Expand(Read("AdmiraltyWindow.xaml"), Read);
    }

    private static List<T> LaidOut<T>(string xaml, AdmiraltyViewModel model, string where, double width, double height, Func<FrameworkElement, List<T>> read)
    {
        var root = (FrameworkElement)GUI.ParseXaml(xaml);
        root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        Layout.Settle(view, root, ref time);
        Layout.Check(root, where);
        return read(root);
    }

    public static void TheStrikeBriefingLaysOut() => InWar(sim =>
    {
        string xaml = WindowXaml();
        AdmiraltyOrder order = Site(sim, LandTargetKind.Factory);
        AdmiraltyViewModel model = Model(sim);
        Ticks(model);
        model.Offers.Single(c => c.Order == order).SelectCommand.Execute(null);
        Ticks(model);
        // (Two rows of different widths: the columns line up, as a grid.)
        model.Brief.Reach.Clear();
        model.Brief.Reach.Add(new ReachRow { From = "CVBG Midway", What = "Midway's air wing: 5 A-6E, 10 A-7E", Distance = "344 nm" });
        model.Brief.Reach.Add(new ReachRow { From = "SUBRON 7", What = "Omaha SSN-692: 8 Tomahawks", Distance = "1,422 nm" });
        foreach (var (width, height) in Layout.WindowSizes)
        {
            List<(string Text, double Left)> texts = LaidOut(xaml, model, $"the strike briefing at {width} x {height}", width, height,
                root => Layout.Descendants(root).OfType<TextBlock>().Where(Layout.Shown).Select(t => (t.Text, (double)t.TranslatePoint(new Point(0, 0), root).X)).ToList());
            foreach (string shown in new[] { "WHAT A HIT DOES", "WHY IT IS OFFERED", "WHO CAN REACH IT", "HOW", order.SiteEffect, "SUBRON 7" })
                Assert.True(texts.Any(t => t.Text == shown), $"{width}: {shown} shown");
            double first = texts.First(t => t.Text == "Midway's air wing: 5 A-6E, 10 A-7E").Left, second = texts.First(t => t.Text == "Omaha SSN-692: 8 Tomahawks").Left;
            Assert.True(Math.Abs(first - second) < 1, $"{width}: the weapons' column lines up ({first:0}, {second:0})");
        }
        NothingLogged("the strike briefing");
    });

    public static void TheLandStrikePlannerLaysOut()
    {
        string xaml = WindowXaml();
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        sim.State.NextOperation = sim.State.Now.AddDays(30);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model);
        model.PlanSwitch.Command.Execute(null);
        PlanCard card = model.Planner;
        foreach (OperationTemplate type in new[] { OperationTemplate.LandStrike, OperationTemplate.Amphibious })
        {
            card.Types.Single(t => t.Template == type).Command.Execute(null);
            foreach (var (width, height) in Layout.WindowSizes)
            {
                string where = $"the planner ({type}) at {width} x {height}";
                List<Button> buttons = LaidOut(xaml, model, where, width, height, root => Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).ToList());
                Assert.True(buttons.Count(b => card.Types.Any(t => t.Command == b.Command)) == Admiralty.PlanTypes.Length, $"{where}: the tiles");
                if (type == OperationTemplate.LandStrike)
                    Assert.True(card.ChartTargets.Count > 0 && buttons.Count(b => card.Targets.Any(r => r.SelectCommand == b.Command)) >= card.Targets.Count * 2, $"{where}: each target in the list and on the chart");
            }
        }
        NothingLogged("the planner");
    }

    private static AdmiraltyViewModel RealStrikePlanner(string campaign, bool carriersAtSea = false)
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign(campaign));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = SnapshotCatalog.Load(definition.start.Year);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        // (Tutorial lessons) The planner is locked while the tutorial's lessons run: the chart is tested as it is in free play.
        sim.State.Lesson = null;
        // (A carrier in port is no longer counted in reach: put to sea where they lie, for a chart that needs their air wings.)
        if (carriersAtSea && sim.Air.Deck != null)
            foreach (TaskForce group in sim.State.TaskForces.Where(t => sim.State.IsPlayerSide(t.SideId) && !t.AtSea && sim.Air.Deck.Carriers(t).Any()).ToList())
            {
                sim.Orders.Sortie(group);
                group.LeavingPortUntil = default;
                group.Route.Clear();
            }
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        sim.State.NextOperation = sim.State.Now.AddDays(30);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model);
        model.PlanSwitch.Command.Execute(null);
        model.Planner.Types.Single(t => t.Template == OperationTemplate.LandStrike).Command.Execute(null);
        return model;
    }

    private const double DiamondSize = 12, BadgeSize = 17;

    // The window's points of a stretch of a chart's element (through the chart's Viewbox).
    private static (Point From, Point To) Box(FrameworkElement e, FrameworkElement root, double width, double height) => (e.TranslatePoint(new Point(0, 0), root), e.TranslatePoint(new Point((float)width, (float)height), root));

    private static (Point From, Point To) Box(FrameworkElement e, FrameworkElement root) => Box(e, root, e.ActualWidth, e.ActualHeight);

    private static bool Apart((Point From, Point To) a, (Point From, Point To) b) => a.To.X <= b.From.X || b.To.X <= a.From.X || a.To.Y <= b.From.Y || b.To.Y <= a.From.Y;

    private static List<Noesis.Path> Diamonds(FrameworkElement root) => Layout.Descendants(root).OfType<Noesis.Path>().Where(p => p.DataContext is PlanForce && p.ToolTip != null && Layout.Shown(p)).ToList();

    private static List<(Point From, Point To)> Badges(FrameworkElement root) =>
        Layout.Descendants(root).OfType<Grid>().Where(g => g.DataContext is PlanArea && Layout.Shown(g) && g.Width == BadgeSize).Select(g => Box(g, root)).ToList();

    private static List<TextBlock> ForceNames(FrameworkElement root) => Layout.Descendants(root).OfType<TextBlock>().Where(t => t.DataContext is PlanForce && Layout.Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();

    // On the real theatres the targets crowd, from Java to Sakhalin. Laid out by Noesis with the chart's own frame, in a font wider than the game's: whichever target is chosen, no two names on the chart
    // overlap, those of who can reach it included, no name lies over a pin, a diamond or a numbered badge, and a pin without its name is the size of its dot. The landing's chart runs the same placing.
    public static void TheStrikeChartsNamesStayApart()
    {
        string xaml = WindowXaml();
        var (width, height) = Layout.WindowSizes.Last();
        foreach (string campaign in new[] { "east_asia_1985", "pacific_1985_red_tide", "atlantic_1972_hold_the_gap", "black_sea_1985_tutorial" })
        {
            AdmiraltyViewModel model = RealStrikePlanner(campaign);
            PlanCard card = model.Planner;
            int rows = card.Targets.Count;
            Assert.True(rows > 0, $"{campaign}: its targets");
            for (int i = 0; i < rows; i++)
            {
                card.Targets[i].SelectCommand.Execute(null);
                string where = $"{campaign}, the chart with {card.Targets[i].Name} chosen";
                Assert.True(card.ChartTargets.Count == rows && card.ChartTargets.Last().Name == card.Targets[i].Name && card.ChartTargets.Last().HasName, $"{where}: every pin there, the chosen one on top and named");
                List<(Point From, Point To)> diamonds = null, badges = null;
                var shown = LaidOut(xaml, model, where, width, height, root =>
                {
                    diamonds = Diamonds(root).Select(d => Box(d, root, DiamondSize, DiamondSize)).ToList();
                    badges = Badges(root);
                    var found = new List<(PlanChartTarget Target, string Text, Point From, Point To, Point Left, Point Right, Point Dot, double Width, double Height)>();
                    foreach (Button b in Layout.Descendants(root).OfType<Button>().Where(b => b.DataContext is PlanChartTarget))
                    {
                        TextBlock words = Layout.Descendants(b).OfType<TextBlock>().First();
                        // (The name's part of the button runs from the pin's right edge.)
                        found.Add(((PlanChartTarget)b.DataContext, words.Text, words.TranslatePoint(new Point(0, 0), root), words.TranslatePoint(new Point(words.ActualWidth, words.ActualHeight), root),
                                   b.TranslatePoint(new Point(10, 0), root), b.TranslatePoint(new Point(b.ActualWidth, b.ActualHeight), root), b.TranslatePoint(new Point(5, b.ActualHeight / 2), root), b.ActualWidth, b.ActualHeight));
                    }
                    foreach (TextBlock words in ForceNames(root))
                        found.Add((null, words.Text, words.TranslatePoint(new Point(0, 0), root), words.TranslatePoint(new Point(words.ActualWidth, words.ActualHeight), root), default, default, default, 0, 0));
                    return found;
                });
                var pins = shown.Where(s => s.Target != null).ToList();
                var names = shown.Where(s => !string.IsNullOrEmpty(s.Text)).ToList();
                Assert.True(pins.Count == rows, $"{where}: {pins.Count} pins");
                Assert.True(pins.Count(p => p.Target.HasName) >= Math.Min(4, rows - 1), $"{where}: only {pins.Count(p => p.Target.HasName)} target names");
                for (int a = 0; a < names.Count; a++)
                    for (int c = a + 1; c < names.Count; c++)
                        Assert.True(Apart((names[a].From, names[a].To), (names[c].From, names[c].To)), $"{where}: {names[a].Text} and {names[c].Text} overlap");
                foreach (var name in names.Where(n => n.Target == null || n.Target.Pickable))
                {
                    foreach (var pin in pins.Where(p => p.Target != name.Target))
                    {
                        (Point from, Point to) = name.Target == null ? (name.From, name.To) : (name.Left, name.Right);
                        Assert.True(pin.Dot.X < from.X || pin.Dot.X > to.X || pin.Dot.Y < from.Y || pin.Dot.Y > to.Y, $"{where}: {name.Text} lies over {pin.Target.Name}'s pin");
                    }
                    Assert.True(diamonds.Concat(badges).All(mark => Apart((name.From, name.To), mark)), $"{where}: {name.Text} lies over a diamond or a badge");
                }
                foreach (var bare in pins.Where(p => !p.Target.HasName))
                    Assert.True(bare.Width == 10 && bare.Height == 10, $"{where}: {bare.Target.Name}'s pin is {bare.Width} x {bare.Height}");
            }
            LandingChartsKeepTheirNamesApart(campaign, model, xaml, width, height);
        }
        NothingLogged("the strike chart");
    }

    // The landing's chart, Strike first ticked as it is by default, with every target chosen: who can strike keeps clear of the bases' pins and their names, of each other, of the diamonds and of the badges;
    // a striking field that is a pin has no second name.
    private static void LandingChartsKeepTheirNamesApart(string campaign, AdmiraltyViewModel model, string xaml, double width, double height)
    {
        PlanCard card = model.Planner;
        card.Types.Single(t => t.Template == OperationTemplate.Amphibious).Command.Execute(null);
        int rows = card.Targets.Count, marks = 0;
        Assert.True(rows > 0, $"{campaign}: its landings");
        for (int i = 0; i < rows; i++)
        {
            card.Targets[i].SelectCommand.Execute(null);
            string where = $"{campaign}, the landing at {card.Targets[i].Name}";
            bool Named(PlanForce force) => card.Pins.Any(p => p.Name == force.Name || p.Name.StartsWith(force.Name + ", ") || p.Name.EndsWith(", " + force.Name));
            Assert.True(card.Forces.Where(f => f.MarkVisibility == Visibility.Visible).All(f => !Named(f) || f.Label == ""), $"{where}: a field with its own pin named twice");
            var forces = new List<(string Text, (Point From, Point To) Box)>();
            var others = new List<(string Text, (Point From, Point To) Box)>();
            LaidOut(xaml, model, where, width, height, root =>
            {
                foreach (FrameworkElement pin in Layout.Descendants(root).OfType<FrameworkElement>().Where(e => e.DataContext is ChartPin c && card.Pins.Contains(c) && Layout.Shown(e) && (e is TextBlock || e is Ellipse)))
                    others.Add((pin is TextBlock t ? $"the pin's name {t.Text}" : $"{((ChartPin)pin.DataContext).Name}'s dot", Box(pin, root)));
                others.AddRange(Badges(root).Select(badge => ("a badge", badge)));
                foreach (Noesis.Path diamond in Diamonds(root))
                {
                    others.Add(($"{((PlanForce)diamond.DataContext).Name}'s diamond", Box(diamond, root, DiamondSize, DiamondSize)));
                    marks++;
                }
                forces.AddRange(ForceNames(root).Select(words => (words.Text, Box(words, root))));
                return forces;
            });
            for (int a = 0; a < forces.Count; a++)
            {
                for (int c = a + 1; c < forces.Count; c++)
                    Assert.True(Apart(forces[a].Box, forces[c].Box), $"{where}: {forces[a].Text} and {forces[c].Text} overlap");
                foreach (var (text, box) in others)
                    Assert.True(Apart(forces[a].Box, box), $"{where}: {forces[a].Text} lies over {text}");
            }
        }
        Assert.True(marks > 0, $"{campaign}: a landing's chart with who can strike it");
    }

    // A name left of its diamond ends at the diamond: the words at the right of the box the room was claimed at; the charts' other names keep their own width.
    public static void ANameLeftOfItsDiamondEndsBesideIt()
    {
        string xaml = WindowXaml();
        var (width, height) = Layout.WindowSizes.Last();
        AdmiraltyViewModel model = RealStrikePlanner("east_asia_1985", carriersAtSea: true);
        PlanCard card = model.Planner;
        int flipped = 0;
        for (int i = 0; i < card.Targets.Count; i++)
        {
            card.Targets[i].SelectCommand.Execute(null);
            foreach (var (name, alignment, ends, wide, own) in LaidOut(xaml, model, $"the chart with {card.Targets[i].Name} chosen", width, height, root => ForceNames(root).Select(t =>
                     {
                         var force = (PlanForce)t.DataContext;
                         return (t.Text, t.TextAlignment, End: Canvas.GetLeft(t) + t.ActualWidth - force.Left, t.ActualWidth, Own: force.NameWidth);
                     }).ToList()))
            {
                if (alignment != TextAlignment.Right)
                {
                    Assert.True(double.IsNaN(own) && wide > 0, $"{name}: to the right of its diamond, its own width ({wide})");
                    continue;
                }
                flipped++;
                Assert.True(Math.Abs(ends + 4) < 0.01 && Math.Abs(wide - own) < 0.01, $"{name} ends {ends} from its diamond's left, {wide} wide");
            }
        }
        Assert.True(flipped > 0, "(a name left of its diamond)");
    }

    // Real mouse events through the view: every pin on screen picks its own target, the ones under the chosen name included (the chosen pin takes no click).
    public static void AClickOnTheChartPicksThatTarget()
    {
        string xaml = WindowXaml();
        AdmiraltyViewModel model = RealStrikePlanner("east_asia_1985");
        var (width, height) = Layout.WindowSizes.Last();
        var root = (FrameworkElement)GUI.ParseXaml(xaml);
        root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        Layout.Settle(view, root, ref time);
        Button Pin(string name) => Layout.Descendants(root).OfType<Button>().First(b => b.DataContext is PlanChartTarget t && t.Name == name);
        Point Dot(Button pin) => pin.TranslatePoint(new Point(5, pin.ActualHeight / 2), root);
        bool Click(Button pin)
        {
            var target = (PlanChartTarget)pin.DataContext;
            Point p = Dot(pin);
            int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
            // (The column is not scrolled here: what lies below the window's foot takes no mouse.)
            if (y < 0 || y >= height)
                return false;
            view.MouseMove(x, y);
            view.Update(time += 0.1);
            view.MouseButtonDown(x, y, MouseButton.Left);
            view.MouseButtonUp(x, y, MouseButton.Left);
            view.Update(time += 0.1);
            Layout.Settle(view, root, ref time);
            Assert.True(model.PlanningDraft.Target.Name == target.Name, $"a click on {target.Name} ({x}, {y}, bare: {!target.HasName}) chose {model.PlanningDraft.Target.Name}");
            return true;
        }
        var tried = new HashSet<string>();
        int clicks = 0;
        for (int round = 0; round < model.Planner.Targets.Count * 2; round++)
        {
            Button next = Layout.Descendants(root).OfType<Button>().FirstOrDefault(b => b.DataContext is PlanChartTarget t && !t.Selected && !tried.Contains(t.Name));
            if (next == null)
                break;
            tried.Add(((PlanChartTarget)next.DataContext).Name);
            if (Click(next))
                clicks++;
        }
        Assert.True(clicks >= 6, $"{clicks} pins clicked");
        // (The walk above never sets one up: the real pairs, the pin seen to lie under the chosen pin's button first.)
        foreach (var (chosen, under) in new[] { ("Tsoying", "Ching Chuan Kang AB"), ("Zhoushan", "Shanghai") })
        {
            model.Planner.Targets.Single(r => r.Name == chosen).SelectCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            Button top = Pin(chosen), below = Pin(under);
            Point dot = Dot(below), from = top.TranslatePoint(new Point(0, 0), root), to = top.TranslatePoint(new Point(top.ActualWidth, top.ActualHeight), root);
            Assert.True(dot.X >= from.X && dot.X <= to.X && dot.Y >= from.Y && dot.Y <= to.Y, $"({under}'s pin under {chosen}'s button: {dot} in {from} to {to})");
            Assert.True(Click(below), $"({under}'s pin on screen)");
        }
        NothingLogged("clicks on the chart");
    }

    // A diamond with no room for its name has only its tooltip to say who it is (the rows give counts): real mouse events over each one nothing else lies on, on every chart of the theatre.
    public static void ADiamondsTooltipNamesIt()
    {
        string xaml = WindowXaml();
        AdmiraltyViewModel model = RealStrikePlanner("east_asia_1985");
        var (width, height) = Layout.WindowSizes.Last();
        var root = (FrameworkElement)GUI.ParseXaml(xaml);
        root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
        View view = GUI.CreateView(root);
        view.SetSize((int)width, (int)height);
        double time = 0;
        Layout.Settle(view, root, ref time);
        PlanCard card = model.Planner;
        int hovered = 0, nameless = 0;
        for (int i = 0; i < card.Targets.Count; i++)
        {
            card.Targets[i].SelectCommand.Execute(null);
            Layout.Settle(view, root, ref time);
            List<Noesis.Path> diamonds = Diamonds(root);
            var buttons = Layout.Descendants(root).OfType<Button>().Where(b => b.DataContext is PlanChartTarget t && t.Pickable).Select(b => Box(b, root)).ToList();
            Point Centre(Noesis.Path d) => d.TranslatePoint(new Point(6, 6), root);
            bool Covers((Point From, Point To) box, Point p) => p.X >= box.From.X && p.X <= box.To.X && p.Y >= box.From.Y && p.Y <= box.To.Y;
            foreach (Noesis.Path diamond in diamonds)
            {
                Point p = Centre(diamond);
                var force = (PlanForce)diamond.DataContext;
                int x = (int)Math.Round(p.X), y = (int)Math.Round(p.Y);
                // (What lies on top takes the mouse: a pin's button, a diamond drawn later, the chart's caption; the window's foot takes none.)
                bool onTop = buttons.Any(b => Covers(b, p)) || diamonds.Skip(diamonds.IndexOf(diamond) + 1).Any(d => Covers(Box(d, root, DiamondSize, DiamondSize), p));
                HitTestResult hit = VisualTreeHelper.HitTest(root, p);
                if (onTop || y < 0 || y >= height || hit.VisualHit is TextBlock || hit.VisualHit is Border)
                    continue;
                int opened = 0;
                ToolTipEventHandler counted = (s, e) => opened++;
                diamond.ToolTipOpening += counted;
                view.MouseMove(x, y);
                for (int n = 0; n < 40 && opened == 0; n++)
                    view.Update(time += 0.1);
                Assert.True(diamond.IsMouseOver && opened == 1 && (string)diamond.ToolTip == force.Name, $"{card.Targets[i].Name}'s chart, the diamond of {force.Name} at ({x}, {y}): mouse over {diamond.IsMouseOver}, tooltips {opened}, reading {diamond.ToolTip}");
                diamond.ToolTipOpening -= counted;
                view.MouseMove(0, 0);
                for (int n = 0; n < 10; n++)
                    view.Update(time += 0.1);
                hovered++;
                if (string.IsNullOrEmpty(force.Label))
                    nameless++;
            }
        }
        Assert.True(hovered >= 10 && nameless > 0, $"{hovered} diamonds hovered, {nameless} of them nameless");
        NothingLogged("the diamonds' tooltips");
    }

    // The greyed tick's reason, however long, wraps inside the draft's panel at the least window (white-space: normal).
    public static void TheGreyedStrikeFirstStaysInItsPanel()
    {
        string xaml = WindowXaml();
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        sim.State.NextOperation = sim.State.Now.AddDays(30);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model);
        model.PlanSwitch.Command.Execute(null);
        model.Planner.Types.Single(t => t.Template == OperationTemplate.Amphibious).Command.Execute(null);
        PlanCard card = model.Planner;
        const string reason = "No strike aircraft of yours can reach Qingdao-Liuting AB, Qingdao's airfield, and no other enemy airfield lies within reach of the landing for the staff to name in its place.";
        card.StrikeFirstEnabled = false;
        card.StrikeFirstNote = reason;
        foreach (var (width, height) in Layout.WindowSizes)
        {
            string where = $"the greyed tick at {width} x {height}";
            var (x, shownWidth, right, shownHeight) = LaidOut(xaml, model, where, width, height, root =>
            {
                TextBlock note = Layout.Descendants(root).OfType<TextBlock>().Single(t => t.Text == reason);
                Assert.True(Layout.Shown(note), $"{where}: shown");
                var box = Layout.Descendants(root).OfType<CheckBox>().Single(c => Layout.Descendants(c).Contains(note));
                double left = note.TranslatePoint(new Point(0, 0), root).X;
                return new List<(double, double, double, double)> { (left, note.ActualWidth, box.TranslatePoint(new Point(box.ActualWidth, 0), root).X, note.ActualHeight) };
            }).Single();
            Assert.True(x + shownWidth <= right + 0.5 && right <= width + 0.5, $"{where}: its right edge {x + shownWidth:0}, the tick's {right:0} of {width:0}");
            if (width < 1200)
                Assert.True(shownHeight > 20, $"{where}: wrapped ({shownHeight:0} high)");
        }
        NothingLogged("the greyed tick");
    }

    public static void TheLandingsStrikeFirstTick()
    {
        CampaignDefinition definition = CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
        var nav = new NavGrid(Heightmap.Load(definition.bounds, TestPaths.Heightmap).Carve(definition.straits), definition.bounds);
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(definition, catalog, new StartOptions { NewRules = true }), nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        sim.State.NextAdmiraltyOrder = sim.State.Now.AddDays(30);
        sim.State.NextOperation = sim.State.Now.AddDays(30);
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        Ticks(model);
        model.PlanSwitch.Command.Execute(null);
        PlanTypeTile tile = model.Planner.Types.Single(t => t.Template == OperationTemplate.Amphibious);
        Assert.True(tile.Enabled, "(a landing can be planned at the start of the real campaign)");
        tile.Command.Execute(null);
        PlanCard card = model.Planner;
        Assert.True(card.StrikeFirstVisibility == Visibility.Visible, "the tick");
        PlanTargetRow reachable = card.Targets.FirstOrDefault(r => sim.Admiralty.StrikeFirstOn(r.Target).Field != null), beyond = card.Targets.FirstOrDefault(r => sim.Admiralty.StrikeFirstOn(r.Target).Field == null);
        if (beyond != null)
        {
            beyond.SelectCommand.Execute(null);
            Assert.True(!card.StrikeFirstEnabled && !card.StrikeFirstOn && card.StrikeFirstNote == sim.Admiralty.StrikeFirstOn(beyond.Target).Off && card.StrikeFirstTip == card.StrikeFirstNote && model.PlanningDraft.Phases.All(p => !p.Optional),
                        $"greyed with its reason: {card.StrikeFirstNote}");
        }
        Assert.True(reachable != null, $"(a landing whose field aircraft reach: {string.Join(" | ", card.Targets.Select(r => $"{r.Name}: {sim.Admiralty.StrikeFirstOn(r.Target).Off}"))})");
        // The real list's first row, a port with no airfield near: the port itself is struck first (Chinhae).
        PlanTargetRow chinhae = card.Targets.Single(r => r.Name == "Chinhae");
        chinhae.SelectCommand.Execute(null);
        Assert.True(sim.Admiralty.StrikeFirstOn(chinhae.Target).Field?.name == "Chinhae" && card.StrikeFirstEnabled && card.StrikeFirstOn && tile.Count == "3 phases", $"Chinhae: {card.StrikeFirstNote}, {tile.Count}");
        Assert.True(card.Phases[0].Title == "Strike Chinhae" && card.Phases[0].Note.StartsWith(" · one strike of 200 or more · in reach: "), $"{card.Phases[0].Title}{card.Phases[0].Note}");
        Assert.True(card.Summary == "Take Chinhae from the sea: Chinhae struck first, the port blockaded, then a landing.", card.Summary);
        // Its chart: the strike's ring and the blockade's, numbered, the landing no badge of its own; a line to the target even from off the chart.
        Assert.True(card.Areas.Select(a => a.Number).SequenceEqual(new[] { "1", "2" }) && card.Areas[0].Size < card.Areas[1].Size, string.Join(",", card.Areas.Select(a => $"{a.Number}:{a.Size:0}")));
        Assert.True(card.Forces.Count > 0 && card.Forces.All(f => f.Line != null), "who can strike it, a line to it");
        Assert.True(card.Forces.All(f => f.MarkVisibility == Visibility.Visible) || card.Forces.Count == 1, "from the edge: only the nearest, no diamond");
        // Another type up: the tile's usual two phases again.
        Open(model, OperationTemplate.LandStrike, opened: true);
        Assert.True(tile.Count == "2 phases", $"another type up: {tile.Count}");
        tile.Command.Execute(null);
        card = model.Planner;
        reachable = card.Targets.First(r => sim.Admiralty.StrikeFirstOn(r.Target).Field != null);
        reachable.SelectCommand.Execute(null);
        int with = model.PlanningDraft.Phases.Count;
        Assert.True(card.StrikeFirstEnabled && card.StrikeFirstOn && card.StrikeFirstNote == "an optional first phase, while aircraft can reach" && model.PlanningDraft.Phases[0].Optional && model.PlanningDraft.Phases[0].Kind == OrderKind.LandStrike,
                    "ticked by default where aircraft reach");
        Assert.True(tile.Count == $"{with} phases" && card.Phases[0].Under.Contains("the landing goes on") && card.Phases[0].UnderVisibility == Visibility.Visible && card.Phases[1].UnderVisibility == Visibility.Collapsed, $"the tile: {tile.Count}");
        Assert.True(card.RewardNoteVisibility == Visibility.Visible && card.RewardNote.StartsWith("of which the strike: +80 renown · +100 points"), card.RewardNote);
        Assert.True(card.Estimate.Contains("of your ships can be there in time") && card.Estimate.EndsWith("enough."), card.Estimate);
        // A time he set on a later phase survives the tick.
        card.Phases[1].MoreCommand.Execute(null);
        double set = model.PlanningDraft.Phases[1].DurationHours;
        card.StrikeFirstOn = false;
        Assert.True(model.PlanningDraft.Phases.Count == with - 1 && model.PlanningDraft.Phases.All(p => !p.Optional) && model.PlanningDraft.Phases[0].DurationHours == set && tile.Count == $"{with - 1} phases" && card.RewardNoteVisibility == Visibility.Collapsed, $"unticked: {tile.Count}");
        card.StrikeFirstOn = true;
        Assert.True(model.PlanningDraft.Phases.Count == with && model.PlanningDraft.Phases[1].DurationHours == set, "ticked again");
        // Under way, the strike failed: phase 1 in red, the next running on, the line under the phases.
        card.IssueCommand.Execute(null);
        AdmiraltyOperation operation = sim.State.Operations.Last(o => o.Planned);
        Ticks(model);
        AdmiraltyOrder strike = sim.Admiralty.PhasesOf(operation).First(p => p.Optional);
        Assert.True(strike.Status == OrderStatus.Active && model.Brief.Kind == "OPERATION · amphibious · your plan, under way", model.Brief.Kind);
        strike.Deadline = sim.State.Now.AddMinutes(-1);
        sim.Advance(sim.State.Now.AddMinutes(10));
        Ticks(model);
        Assert.True(strike.Status == OrderStatus.Failed && sim.Admiralty.PhasesOf(operation).Skip(1).First().Status == OrderStatus.Active, $"the phase {strike.Status}, the next {sim.Admiralty.PhasesOf(operation).Skip(1).First().Status}");
        Assert.True(model.Brief.Phases[0].Value.EndsWith(sim.Admiralty.StrikePhaseFailed(strike)) && sim.Admiralty.StrikePhaseFailed(strike).StartsWith("failed: time ran out with ") && model.Brief.Phases[0].Brush == AdmiraltyViewModel.WarnText, model.Brief.Phases[0].Value);
        Assert.True(model.Brief.PhasesNoteVisibility == Visibility.Visible && model.Brief.PhasesNote == $"The strike phase failed: its reward (+{strike.RewardRenown} renown · +{strike.RewardPoints} points) is lost. The landing goes on, and a later phase failing still fails the operation.", model.Brief.PhasesNote);
        Assert.True(model.Brief.Facts.Single(f => f.Label == "REWARD").Value.EndsWith("points left to earn"), model.Brief.Facts.Single(f => f.Label == "REWARD").Value);
    }
}
