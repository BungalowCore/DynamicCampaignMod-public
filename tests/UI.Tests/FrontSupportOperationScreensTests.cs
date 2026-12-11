using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;

// (Rework G10, stage C) The Front support operation on the real view models: the planner's tile, its
// two variants, Career's proposal and the answer's briefing, the operation on the board; the Fronts window's lines appearing and clearing; the outcome papers and their chart.
internal static class FrontSupportOperationScreensTests
{
    private sealed class Pictures : IAdmiraltyPictures, IFleetPictures, IPaperPictures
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
        public ImageSource Paper() => _image;
        public ImageSource Emblem(string navyId) => _image;
        public object KindIcon(char kind, bool ours) => null;
    }

    private const string Blue = "blue", Red = "red", Korea = "korea", Tsuiki = "tsuiki", Bomber = "usaf_b-52g";

    private static LoadoutSpec[] Loads(string ini) => ini == Bomber
        ? new[] { new LoadoutSpec { Name = "StrikeHeavy", ReadyUpMinutes = 30, CoolDownMinutes = 240, RangeFactor = 1.25, Weapons = { ["bomb"] = 12 }, FuelKg = 20000 } }
        : new LoadoutSpec[0];

    private static NavGrid _nav;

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
            sim.AI.Memory(Red).NextPlan = sim.AI.Memory(Red).NextReact = DateTime.MaxValue;
            sim.State.NextAdmiraltyOrder = sim.State.NextOperation = sim.State.NextSiteLook = DateTime.MaxValue;
            test(sim);
        }
        finally
        {
            FixedCatalog.ExtraLoadouts = null;
        }
    }

    private static Squadron Based(CampaignSim sim)
    {
        Squadron wing = sim.State.Squadrons.First(s => s.Name == "43rd Bomb Wing");
        wing.BaseId = Tsuiki;
        while (wing.Airframes.Count > 4)
            wing.Airframes.RemoveAt(wing.Airframes.Count - 1);
        while (wing.Airframes.Count < 4)
            wing.Airframes.Add(new Airframe { Id = sim.State.NextId(), UnitIni = Bomber, Status = AirframeStatus.Ready });
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Ready;
        BaseStock stock = sim.State.StockOf(Tsuiki);
        stock.JetFuelT = 5000;
        foreach (var supply in SupplyClasses.ByClass(sim.Catalog, new Dictionary<string, int> { ["bomb"] = 1 }))
            stock.Add(supply.Key, 500);
        return wing;
    }

    private static void FleetPost(CampaignSim sim)
    {
        sim.State.Sectors = SectorMap.For(sim.State.Definition);
        sim.State.Mode = CampaignMode.Career;
        sim.State.Command.Sync(sim.State);
        CommandNode fleet = sim.State.Command.FleetOf(sim.State.Command.NodeOfBase(Tsuiki));
        sim.State.CareerProgress.Rank = 3;
        Assert.True(Career.SetPlayerNode(sim.State, fleet, tell: false) == null, "(his post)");
        Promotions.Tick(sim.State, sim.Catalog);
    }

    private static void NoRailLeft(CampaignSim sim)
    {
        for (int guard = 0; guard < 80; guard++)
        {
            List<LandSitePlace> sites = sim.Admiralty.SitesFor(Blue, LandTargetKind.RailJunction).Where(s => s.FrontId == Korea).ToList();
            if (sites.Count == 0)
                return;
            foreach (LandSitePlace site in sites)
                sim.Fronts.Rail.Cut(site.RailId);
        }
    }

    private static AdmiraltyViewModel Model(CampaignSim sim)
    {
        var model = new AdmiraltyViewModel(sim, new Pictures(), t => { }, g => { });
        model.Refresh();
        model.Refresh();
        return model;
    }

    private static PlanCard OpenFronts(AdmiraltyViewModel model)
    {
        model.PlanSwitch.Command.Execute(null);
        PlanCard card = model.Planner;
        card.Types.Single(t => t.Name == "Front support").Command.Execute(null);
        return card;
    }

    private static string Fact(AdmiraltyViewModel model, string label) => model.Brief.Facts.Single(f => f.Label == label).Value;

    private static void PushedBack(CampaignSim sim)
    {
        for (int day = 1; day >= 0; day--)
            for (int i = 0; i < 4; i++)
                sim.State.Fronts.Tally(sim.State.Now.AddHours(-12 - 24 * day), Korea, Red);
    }

    // --- 6: the planner ------------------------------------------------------------------------------------------------------------------------------------

    public static void TheTileAndAFrontReadAsDesigned() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyViewModel model = Model(sim);
        PlanCard card = OpenFronts(model);
        PlanTypeTile tile = card.Types.Single(t => t.Name == "Front support");
        Assert.True(tile.Enabled && tile.On && tile.Count == "2 phases" && card.Coming.All(c => c.Name != "Front support"), $"the tile: {tile.Count}");
        Assert.True(card.TargetHead == "TARGET · fronts being fought, nearest first, or click one on the chart" && card.TimeHead == "IN REACH", card.TargetHead);
        PlanTargetRow row = card.Targets.Single(r => r.Target.FrontId == Korea);
        Assert.True(row.Name == "Korea" && row.Note == "  being fought" && row.InTime == "4 aircraft", $"{row.Name} {row.Note} {row.InTime}");
        row.SelectCommand.Execute(null);
        Assert.True(card.ChartVisibility == Visibility.Visible && card.Areas.Count == 0 && card.FrontLine != null && card.ChartTargets.Any(t => t.Label == "Korea") && card.Forces.Any(), "the front on the chart, its forces and no rings");
        Assert.True(card.ChartNote == " · the front; the rail target is picked as its phase begins", card.ChartNote);
    });

    public static void ItsTwoPhasesReadAsDesigned() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyViewModel model = Model(sim);
        PlanCard card = OpenFronts(model);
        card.Targets.Single(r => r.Target.FrontId == Korea).SelectCommand.Execute(null);
        Assert.True(card.Kind == "OPERATION · front support · your plan, not yet issued" && card.Summary == "Cut the rail that feeds the Korea front, then fly air support over it: 8 strike aircraft take 30 % off the enemy there.", card.Summary);
        Assert.True(card.PhasesHead == "PHASES" && card.Phases.Count == 2, card.PhasesHead);
        PlanPhaseRow rail = card.Phases[0], air = card.Phases[1];
        Assert.True(rail.Title == "Cut the rail that feeds the Korea front" && rail.Note == " · one strike of 200 or more · target picked as this phase begins" && rail.StepVisibility == Visibility.Visible && rail.StepButtonsVisibility == Visibility.Visible && rail.CanLess && rail.CanMore && rail.Range.EndsWith("same pay"), $"{rail.Title}{rail.Note} {rail.Range}");
        Assert.True(air.Title == "Air support on the Korea front" && air.Note == " · a squadron of yours from AIR OPS · 3 days at the front" && air.Value == "5 days" && air.StepVisibility == Visibility.Visible && air.StepButtonsVisibility == Visibility.Hidden && air.Range == "fixed, like the order" && !air.CanLess && !air.CanMore, $"{air.Title}{air.Note} {air.Value} {air.Range}");
        Assert.True(air.ValueTip == "An air support order runs 5 days and needs 3 days of aircraft at the front inside them", air.ValueTip);
        air.LessCommand.Execute(null);
        Assert.True(model.PlanningDraft.Phases[1].DurationHours == 120 && air.Value == "5 days", "no stepping it");
        for (int i = 0; i < 40; i++)
            rail.LessCommand.Execute(null);
        Assert.True(!rail.CanLess && model.PlanningDraft.Phases[0].DurationHours == 60, "the rail's: half at the least");
        Assert.True(card.Deadline.StartsWith("2 phases, up to ") && card.Reward == "+260 renown · +360 points" && card.IfFailed == "−30 renown. Calling it off costs the same." && card.Stakes.StartsWith("War will: +5"), $"{card.Deadline} / {card.Reward} / {card.IfFailed} / {card.Stakes}");
        Assert.True(card.Estimate == "4 aircraft can reach the front; 8 strike aircraft give the full 30 %.", card.Estimate);
        Assert.True(card.IssueText == "ISSUE" && card.Foot.StartsWith("A planned operation runs apart"), card.Foot);
    });

    public static void AirSupportAloneHasItsOwnCaptions() => InWar(sim =>
    {
        Based(sim);
        NoRailLeft(sim);
        AdmiraltyViewModel model = Model(sim);
        PlanCard card = OpenFronts(model);
        card.Targets.Single(r => r.Target.FrontId == Korea).SelectCommand.Execute(null);
        Assert.True(card.Phases.Count == 1 && card.PhasesHead == "PHASE" && card.Types.Single(t => t.Name == "Front support").Count == "1 phase", $"{card.PhasesHead}");
        Assert.True(card.ChartNote == " · the front; air support alone, no rail target to pick" && card.Summary == "Fly air support over the Korea front: no rail junction there would starve anything, so it is air support alone.", card.Summary);
        Assert.True(card.Deadline.StartsWith("1 phase, up to 5 days") && card.IfFailed == "−20 renown. Calling it off costs the same.", $"{card.Deadline} / {card.IfFailed}");
    });

    // Proposed in Career, answered at once, the plan closed and its briefing with its phase's junction named.
    public static void CareersProposalAndItsAnswerReadAsDesigned() => InWar(sim =>
    {
        Based(sim);
        FleetPost(sim);
        AdmiraltyViewModel model = Model(sim);
        PlanCard card = OpenFronts(model);
        card.Targets.Single(r => r.Target.FrontId == Korea).SelectCommand.Execute(null);
        Assert.True(card.IssueText.StartsWith("PROPOSE TO ") && card.Foot.Contains("yes when enough of your aircraft can be there in time") && card.Reward == "+25 promotion points" && card.IfFailed.StartsWith("−25 promotion points"), $"{card.IssueText} / {card.Foot} / {card.Reward}");
        string name = sim.Admiralty.NextName(Blue);
        card.IssueCommand.Execute(null);
        model.Refresh();
        Assert.True(!model.Planning && model.SuperiorAnswer.Visibility == Visibility.Visible && model.SuperiorAnswer.Verdict == "APPROVED" && model.SuperiorAnswer.Subject == $"YOUR PLAN FOR OPERATION {name.ToUpperInvariant()}", $"{model.SuperiorAnswer.Verdict} {model.SuperiorAnswer.Subject}");
        Assert.True(model.SuperiorAnswer.Lines.Any(l => l.Contains("CUT THE RAIL THAT FEEDS THE KOREA FRONT, THEN KEEP YOUR SQUADRON OVER IT.")), string.Join(" | ", model.SuperiorAnswer.Lines));
        AdmiraltyOperation op = sim.State.Operations.Single(o => o.Name == name);
        AdmiraltyOrder rail = sim.Admiralty.PhasesOf(op).First();
        OrderBrief b = model.Brief;
        Assert.True(b.Kind == $"OPERATION · front support · your plan, approved by {AdmiraltyViewModel.SuperiorPost(sim.State)}", b.Kind);
        Assert.True(b.Text == "Cut the rail that feeds the Korea front, then fly air support over it: 8 strike aircraft take 30 % off the enemy there.", b.Text);
        Assert.True(b.Phases[0].Value.StartsWith($"Cut the rail at {rail.SiteName} · no strike of 200 yet, due ") && b.Phases[1].Value == "Air support on the Korea front · to come, up to 5 days", $"{b.Phases[0].Value} / {b.Phases[1].Value}");
        Assert.True(Fact(model, "PROGRESS") == "Phase 1 of 2 · no strike of 200 yet" && Fact(model, "DEADLINE").EndsWith(" · phase 1 of 2") && Fact(model, "REWARD") == "+25 promotion points", Fact(model, "PROGRESS"));
        Assert.True(b.ChartCaption == "Target of the order" && b.HowVisibility == Visibility.Collapsed && b.ReachVisibility == Visibility.Collapsed && b.WhyVisibility == Visibility.Collapsed, "the rail phase has its line only");
        OrderCard card2 = model.UnderWay.Single();
        Assert.True(card2.Tag == "STRIKE" && card2.Title == $"Operation {name}" && card2.Phase == "Phase 1 of 2 · no strike of 200 yet" && card2.PlannedVisibility == Visibility.Visible, card2.Phase);
        Assert.True(!model.PlanSwitch.Enabled && model.PlanSwitch.Tip == $"One planned operation at a time: Operation {name} is under way.", model.PlanSwitch.Tip);
    });

    // A plan refused stays open under the answer.
    public static void RefusedTheDraftStays() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        FleetPost(sim);
        foreach (Airframe a in wing.Airframes)
            a.Status = AirframeStatus.Maintenance;
        AdmiraltyViewModel model = Model(sim);
        PlanCard card = OpenFronts(model);
        card.Targets.Single(r => r.Target.FrontId == Korea).SelectCommand.Execute(null);
        Assert.True(card.Estimate == "Nothing of yours can reach the front now." && card.Targets.Single(r => r.Target.FrontId == Korea).InTime == "0 aircraft", card.Estimate);
        card.IssueCommand.Execute(null);
        Assert.True(model.Planning && model.SuperiorAnswer.Verdict == "NOT APPROVED", model.SuperiorAnswer.Verdict);
    });

    // Under way at its air support: how to fly it, and who can reach it.
    public static void AtItsAirSupportPhaseItSaysHowToFlyIt() => InWar(sim =>
    {
        Based(sim);
        NoRailLeft(sim);
        AdmiraltyOperation op = sim.Admiralty.Issue(sim.Admiralty.Draft(OperationTemplate.FrontSupport, sim.Admiralty.PlanTargets(OperationTemplate.FrontSupport).Single(t => t.FrontId == Korea))).Operation;
        AdmiraltyViewModel model = Model(sim);
        model.UnderWay.Single().SelectCommand.Execute(null);
        model.Refresh();
        OrderBrief b = model.Brief;
        Assert.True(b.ChartCaption == "Front of the order" && b.EffectVisibility == Visibility.Visible && b.How == Admiralty.AirHow && b.ReachVisibility == Visibility.Visible && b.Reach.Count == 1, $"{b.ChartCaption} {b.How}");
    });

    // --- 1f: on the board ----------------------------------------------------------------------------------------------------------------------------------

    public static void TheOperationOnTheBoardReadsAsDesigned() => InWar(sim =>
    {
        Based(sim);
        PushedBack(sim);
        AdmiraltyOperation op = sim.Admiralty.OfferOperation(Blue, OperationTemplate.FrontSupport);
        AdmiraltyViewModel model = Model(sim);
        OrderCard card = model.Offers.Single(c => c.Operation == op);
        Assert.True(card.Tag == "OPERATION" && card.Title == $"Operation {op.Name}" && card.Situation == "2 phases · front support · staff warning" && card.Reward == "+260 renown · +360 pts", $"{card.Situation} {card.Reward}");
        Assert.True(card.Chips.SequenceEqual(new[] { "Cut the rail that feeds the Korea front", "Air support on the front" }), string.Join(", ", card.Chips));
        card.SelectCommand.Execute(null);
        model.Refresh();
        OrderBrief b = model.Brief;
        Assert.True(b.Kind.StartsWith("OPERATION · front support · from ") && b.Text == "Cut the rail that feeds the Korea front, then fly air support over it. Each target is picked as its phase begins.", $"{b.Kind} / {b.Text}");
        Assert.True(b.Why == "Our line on the Korea front has gone back two days running." && b.WhyVisibility == Visibility.Visible, b.Why);
        Assert.True(b.Phases[0].Value == "Cut the rail that feeds the Korea front · up to 5 days" && b.Phases[1].Value == "Air support on the Korea front · up to 5 days", b.Phases[0].Value);
        Assert.True(b.PhasesNote == "Phase 1 is an order to strike the rail junction; phase 2 asks for a squadron on the front, put there in AIR OPS.", b.PhasesNote);
        Assert.True(b.EffectVisibility == Visibility.Collapsed && b.How == Admiralty.AirHow && b.HowNote == Admiralty.AirHowNote && b.Reach.Count == 1, $"{b.How}");
        Assert.True(b.ChartCaption == "Front of the order", b.ChartCaption);
        Assert.True(Fact(model, "DEADLINE") == "2 phases, up to 10 days in all" && Fact(model, "REWARD") == "+260 renown · +360 points" && Fact(model, "IF FAILED") == "−30 renown", Fact(model, "DEADLINE"));
        Assert.True(Fact(model, "STAKES") == "War will: +5 if done, −5 if failed", Fact(model, "STAKES"));
        Assert.True(b.Facts.All(f => f.Label != "STAFF WARNING"), "its warning is the line above");
        // Accepted, it runs; the card its phase's.
        Assert.True(sim.Admiralty.Accept(op) == null, "(accepted)");
        Assert.True(sim.Admiralty.PhasesOf(op).First().SiteRailId != null, "picked");
    });

    // --- 5: the Fronts window ------------------------------------------------------------------------------------------------------------------------------

    private static FrontRowView KoreaRow(FrontsViewModel model) => model.Rows.First(r => r.Entry.FrontId == Korea && !r.Entry.Beach);

    private const string Minus = "−";

    public static void TheAirSupportLineAppearsWithItsFigureAndClears() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(sim.Admiralty.Accept(order) == null, "(under way)");
        var model = new FrontsViewModel(sim, new Pictures(), g => { }, (a, b) => { });
        model.Refresh();
        FrontRowView row = KoreaRow(model);
        Assert.True(row.StrikeLinesVisibility == Visibility.Collapsed && model.Detail.AirVisibility == Visibility.Collapsed, "nothing yet");
        Assert.True(sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea) == null, "(put on the front)");
        model.Refresh();
        row = KoreaRow(model);
        row.SelectCommand.Execute(null);
        model.Refresh();
        Assert.True(row.StrikeLinesVisibility == Visibility.Collapsed && model.Detail.AirVisibility == Visibility.Visible && model.Detail.AirFigures[0].Value == "0 %" && model.Detail.AirFigures[0].Sub == "0 of 8 aircraft", "assigned, none there yet: no line and the section at nought");
        order.Progress = 2;
        foreach (string enemy in new[] { Red })
            sim.Fronts.Effects.OverFront(FrontEffects.AirKey(Korea, wing.Id, 0, Bomber), enemy, Korea, 4, sim.State.Now.AddHours(20));
        model.Refresh();
        row = KoreaRow(model);
        Assert.True(row.StrikeLines.SequenceEqual(new[] { $"Air support: 4 aircraft, the enemy here at {Minus}15 % attack and defence." }), string.Join(" | ", row.StrikeLines));
        FrontDetailView d = model.Detail;
        Assert.True(d.StrikeLinesVisibility == Visibility.Collapsed, "air support has its section, not a line under STRIKE EFFECTS");
        Assert.True(d.AirFigures.Select(f => f.Key).SequenceEqual(new[] { "ENEMY ATTACK AND DEFENCE", "DAYS FLOWN" }) && d.AirFigures[0].Value == $"{Minus}15 %" && d.AirFigures[0].Sub == "4 of 8 aircraft" && d.AirFigures[1].Value == "2 of 3" && d.AirFigures[1].Sub == $"order due {TimeText.Day(order.Deadline)}", $"{d.AirFigures[0].Value} {d.AirFigures[1].Sub}");
        Assert.True(d.AirSquadrons.Single().Unit == wing.Name && d.AirSquadrons.Single().What == $"4 {FrontSupports.Designation(sim.Catalog.DisplayName(Bomber))}, {sim.State.Base(Tsuiki).name}" && d.AirSquadrons.Single().Doing == "at home", d.AirSquadrons.Single().What);
        Assert.True(row.Events.Any(e => e.Text == "Aircraft over the front"), "in its last 24 hours");
        int builds = model.Builds;
        model.Refresh();
        Assert.True(model.Builds == builds, "an idle tick builds nothing");
        order.Status = OrderStatus.Completed;
        model.Refresh();
        row = KoreaRow(model);
        Assert.True(row.StrikeLinesVisibility == Visibility.Collapsed && model.Detail.AirVisibility == Visibility.Collapsed, "gone when the order ends");
    });

    public static void TheCoastLineAppearsAndClearsByTheClock() => InWar(sim =>
    {
        var model = new FrontsViewModel(sim, new Pictures(), g => { }, (a, b) => { });
        model.Refresh();
        BaseDefinition port = sim.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Red);
        List<LandCell> coast = sim.Fronts.Map.Cells.Where(c => c.Coast).Take(3).ToList();
        DateTime until = sim.State.Now.AddDays(3);
        sim.Fronts.Effects.OnCells(FrontEffects.Coast, port.id, Red, Korea, coast, FrontEffects.HalfSupply, until);
        model.Refresh();
        string line = $"{port.name} blockaded: enemy divisions on 150 nm of this coast at half-supply strength until {TimeText.Day(until)}.";
        FrontRowView row = KoreaRow(model);
        Assert.True(row.StrikeLines.SequenceEqual(new[] { line }), string.Join(" | ", row.StrikeLines));
        row.SelectCommand.Execute(null);
        model.Refresh();
        Assert.True(model.Detail.StrikeLines.SequenceEqual(new[] { line }) && model.Detail.StrikeLinesVisibility == Visibility.Visible && model.Detail.AirVisibility == Visibility.Collapsed, "under STRIKE EFFECTS");
        foreach (FrontEffect e in sim.State.Fronts.Effects)
            e.Until = sim.State.Now.AddSeconds(-1);
        model.Refresh();
        Assert.True(KoreaRow(model).StrikeLinesVisibility == Visibility.Collapsed && model.Detail.StrikeLinesVisibility == Visibility.Collapsed, "gone by the clock");
    });

    public static void TheReservesLineAppearsAndClears() => InWar(sim =>
    {
        var model = new FrontsViewModel(sim, new Pictures(), g => { }, (a, b) => { });
        model.Refresh();
        var order = new AdmiraltyOrder { Id = sim.State.NextId(), SideId = Blue, Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.Reserves, SiteFrontId = Korea, SiteHolder = Red, SiteBy = "near Wonsan", SiteDid = "done" };
        LandSites.Apply(sim.State, sim.Catalog, order, sim.Fronts, sim.Corps, null);
        model.Refresh();
        FrontRowView row = KoreaRow(model);
        Assert.True(row.StrikeLines.SequenceEqual(new[] { $"Reserves hit near Wonsan: {Minus}20 strength, back in about 2 days." }), string.Join(" | ", row.StrikeLines));
        foreach (LandSiteEffect e in sim.State.LandSiteEffects)
            e.Until = sim.State.Now.AddSeconds(-1);
        model.Refresh();
        Assert.True(KoreaRow(model).StrikeLinesVisibility == Visibility.Collapsed, "gone when it is back");
    });

    public static void AllThreeStandInTheirOrder() => InWar(sim =>
    {
        Squadron wing = Based(sim);
        AdmiraltyOrder air = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(sim.Admiralty.Accept(air) == null && sim.Supports.Assign(wing, Bomber, "StrikeHeavy", 4, "Buff 1", Korea) == null, "(under way)");
        sim.Fronts.Effects.OverFront(FrontEffects.AirKey(Korea, wing.Id, 0, Bomber), Red, Korea, 8, sim.State.Now.AddHours(20));
        BaseDefinition port = sim.State.Definition.bases.First(b => b.kind != BaseKind.AirBase && sim.State.OwnerOf(b.id) == Red);
        sim.Fronts.Effects.OnCells(FrontEffects.Coast, port.id, Red, Korea, sim.Fronts.Map.Cells.Where(c => c.Coast).Take(2), FrontEffects.HalfSupply, sim.State.Now.AddDays(3));
        LandSites.Apply(sim.State, sim.Catalog, new AdmiraltyOrder { Id = sim.State.NextId(), SideId = Blue, Kind = OrderKind.LandStrike, StrikeTarget = LandTargetKind.Reserves, SiteFrontId = Korea, SiteHolder = Red, SiteBy = "near Wonsan", SiteDid = "done" }, sim.Fronts, sim.Corps, null);
        var model = new FrontsViewModel(sim, new Pictures(), g => { }, (a, b) => { });
        model.Refresh();
        FrontRowView row = KoreaRow(model);
        row.SelectCommand.Execute(null);
        model.Refresh();
        Assert.True(row.StrikeLines.Count == 3 && row.StrikeLines[0].StartsWith("Air support: 8 aircraft, the enemy here at −30 %") && row.StrikeLines[1].Contains("blockaded") && row.StrikeLines[2].StartsWith("Reserves hit"), string.Join(" | ", row.StrikeLines));
        Assert.True(model.Detail.StrikeLines.Count == 2 && model.Detail.AirVisibility == Visibility.Visible, string.Join(" | ", model.Detail.StrikeLines));
    });

    public static void TheWindowsHelpSaysWhatTheLinesAre() => InWar(sim =>
    {
        var model = new FrontsViewModel(sim, new Pictures(), g => { }, (a, b) => { });
        Assert.True(model.Help.Contains("Air support:") && model.Help.Contains("A blockaded coast:") && model.Help.Contains("Reserves hit:"), model.Help);
    });

    // --- 7: the papers -------------------------------------------------------------------------------------------------------------------------------------

    private static List<string> Texts(FrameworkElement paper) => Layout.Descendants(paper).OfType<TextBlock>().Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).ToList();

    public static void AnAirSupportPapersChartReadsAsTheBriefings() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOrder order = sim.Admiralty.OfferAirSupportOn(Blue, Korea);
        Assert.True(sim.Admiralty.Accept(order) == null, "(under way)");
        order.AirDays.AddRange(new[] { new DateTime(1985, 6, 9), new DateTime(1985, 6, 10), new DateTime(1985, 6, 11) });
        order.Progress = 3;
        order.AirMost = 8;
        sim.Admiralty.Update(0);
        OrderOutcome outcome = sim.State.Outcomes.Single(o => o.OrderId == order.Id);
        var paper = new OutcomeViewModel(sim, new Pictures(), outcome, () => { }, p => { });
        List<string> texts = Texts(paper.Paper);
        Assert.True(paper.HasChart && texts.Contains("FRONT OF THE ORDER") && !texts.Contains("AREA OF THE ORDER") && texts.Contains("Korea front"), string.Join(" | ", texts.Take(10)));
        Assert.True(outcome.Why == "Aircraft reached the front on 3 days: 9, 10 and 11 Jun. While 8 flew, the enemy's attack and defence there were 30 % lower.", outcome.Why);
    });

    public static void TheOperationsPaperHasItsPhasesAndNoChart() => InWar(sim =>
    {
        Based(sim);
        AdmiraltyOperation op = sim.Admiralty.Issue(sim.Admiralty.Draft(OperationTemplate.FrontSupport, sim.Admiralty.PlanTargets(OperationTemplate.FrontSupport).Single(t => t.FrontId == Korea))).Operation;
        var outcome = new OrderOutcome { Id = sim.State.NextId(), SideId = Blue, OperationId = op.Id, Template = OperationTemplate.FrontSupport, Status = OrderStatus.Completed, At = sim.State.Now, Issued = op.Issued, Title = $"Operation {op.Name}", Why = "" };
        outcome.Phases.Add("Phase 1, cut the rail at Pyongyang: done (+100 points, +80 renown).");
        var paper = new OutcomeViewModel(sim, new Pictures(), outcome, () => { }, p => { });
        Assert.True(!paper.HasChart, "the phases' lines need the paper's width");
        Assert.True(Texts(paper.Paper).Any(t => t.Contains("Accomplished.")) || Texts(paper.Paper).Any(t => t.Contains("ACCOMPLISHED")), string.Join(" | ", Texts(paper.Paper).Take(8)));
    });
}
