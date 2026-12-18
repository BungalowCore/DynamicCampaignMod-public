using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Details;
using DynamicCampaignMod.UI.Ending;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Report;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// (Rework G6) The real Shipyard window's view model in Career below the
// theatre post over the real East Asia 1985 campaign: a Captain's task force (ships only), an air base (aircraft only), a sector (all three), the theatre
// unchanged; REQUEST in place of ORDER, ARRIVES in place of Join at; the superior's four answers on G5's card, the counter-offer taken and left; the request
// under way, one at a time; idle ticks rebuilding and allocating nothing; laid out by the game's Noesis. Ask for air cover's states. The TEMPORARY ship's tag
// and order paper. The end of the war's Your career, built once, and its choice. A ship under a Captain's post listed in the Command tab.
internal static class CareerRequestsViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly IUnitCatalog _catalog;
        private readonly ImageSource _image = new BitmapImage();
        public int Lookups;
        public Pictures(IUnitCatalog catalog) => _catalog = catalog;

        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni)
        {
            Lookups++;
            try
            {
                return (_catalog.Ship(unitIni).TypeAbbr, "Destroyer", _catalog.DisplayName(unitIni) ?? unitIni);
            }
            catch (KeyNotFoundException)
            {
                return ("", "Fighter", _catalog.DisplayName(unitIni) ?? unitIni);
            }
        }

        public ImageSource Profile(string unitIni)
        {
            Lookups++;
            return _image;
        }

        public ImageSource Flag(string nation)
        {
            Lookups++;
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => true;
        public void OpenReference(string unitIni) { }
    }

    private sealed class PaperPictures : IPaperPictures
    {
        public ImageSource Paper() => null;
        public ImageSource Emblem(string navyId) => null;
        public ImageSource Chart(byte[] mask, int width, int height) => null;
        public object KindIcon(char kind, bool ours) => null;
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);
    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    // A Career game on the real campaign at a post of `level` (TaskForce: a Captain's; Base: an air base's; Sector; Theatre), plenty of points, the superior
    // saying only what the rule says, no enemy near any port.
    private static CampaignSim NewSim(CommandLevel level)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        CampaignState state = sim.State;
        state.Mode = CampaignMode.Career;
        state.Command.Sync(state);
        state.NextAdmiraltyOrder = state.Now.AddDays(30);
        state.NextOperation = state.Now.AddDays(30);
        CommandTree tree = state.Command;
        CommandNode post = level switch
        {
            CommandLevel.Theatre => tree.Root,
            CommandLevel.Sector => tree.SectorsOf(tree.Fleets.OrderBy(f => f.Id).First()).OrderBy(s => s.Id).First(),
            CommandLevel.Base => tree.Nodes.First(n => n.Level == CommandLevel.Base && !n.Lost && state.IsPlayerSide(state.OwnerOf(n.BaseId))),
            _ => tree.Nodes.First(n => n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId && t.Ships.Count > 1 && t.Convoy == null && state.IsPlayerSide(t.SideId))),
        };
        state.CareerProgress.Rank = level == CommandLevel.Theatre ? 4 : level == CommandLevel.Sector ? 2 : 0;
        Assert.True(Career.SetPlayerNode(state, post, tell: false) == null, "(his post)");
        Promotions.Tick(state, sim.Catalog);
        state.Points[state.PlayerSideId] = 6000;
        sim.Admiralty.NoCounterRoll = true;
        sim.Shipyards.Threatened = (s, p) => false;
        return sim;
    }

    private static void Ticks(ProcurementViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static void Idle(ProcurementViewModel model, Pictures pictures, string when)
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

    private static List<ShipyardRow> Rows(ProcurementViewModel model) => model.Groups.SelectMany(g => g.Rows).ToList();
    private static List<string> ShownTabs(ProcurementViewModel model) => model.Tabs.Items.Where(t => t.TabVisibility == Visibility.Visible).Select(t => t.Name).ToList();
    private static string Line(ProcurementViewModel model, string label) => model.DetailLines.SingleOrDefault(l => l.Label == label)?.Value;

    private static void Select(ProcurementViewModel model, ShipyardRow row)
    {
        row.SelectCommand.Execute(null);
        Assert.True(model.AskedNow?.Unit == row.Asked.Unit && row.Selected && Rows(model).Count(r => r.Selected) == 1, $"{row.Name} selected");
    }

    // ---- The window, post by post ----

    public static void ACaptainsTaskForceAsksForShips()
    {
        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        var pictures = new Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        Ticks(model, 2);
        List<RequestClass> asked = sim.Admiralty.RequestList(false);
        Assert.True(asked.Count > 0 && sim.Admiralty.RequestList(true).Count == 0, "(ships, no planes)");
        // ((1.0.1 package 5, item 17: all units show even if the player cannot buy them yet) Ships first; the amphibious
        // ships a Captain's task force can't have listed too, greyed, in their own tab.)
        Assert.True(ShownTabs(model).FirstOrDefault() == "Ships" && ShownTabs(model).Count <= 2, $"a task force's tabs: {string.Join(",", ShownTabs(model))}");
        Assert.True(model.BuildHead == "ARRIVES" && model.RequestsTitle == "Requests" && model.CancelNoteVisibility == Visibility.Collapsed && model.NothingText == "Nothing asked for."
                    && model.RequisitionRule.StartsWith("What your superior grants is paid from your points") && model.TabHint.StartsWith("Choose a class; what is above your record"), model.RequisitionRule);
        Assert.True(model.Header.Context == $"New ships and aircraft · asked of {Career.SuperiorName(state)}, who answers at once; granted, they arrive in 8 or 16 hours", model.Header.Context);

        // The list: RequestList's, in the Ships tab; above his record greyed with the points it needs; ((item 17) carriers and battleships too, and the
        // oilers a Captain's task force can't have, greyed with the post that gets them, their group saying so.)
        List<ShipyardRow> rows = Rows(model);
        Assert.True(rows.Count == asked.Count(c => sim.Invasions.LiftOf(new Hull { UnitIni = c.Unit }) == 0), $"the rows {rows.Count} of {asked.Count}");
        ShipyardGroup carriers = model.Groups.FirstOrDefault(g => g.Title == "Carriers");
        Assert.True(carriers != null, $"a Carriers group: {string.Join(",", model.Groups.Select(g => g.Title))}");
        // ((1.0.1) Each carrier says its own rank (Vice Admiral at least); the group says the lowest.)
        string theatre = rows.Where(r => r.Asked.Role == "Carriers").OrderBy(r => r.Asked.NeedsPoints).First().Asked.Barred;
        Assert.True(theatre != null && theatre.StartsWith("Asked for from ") && carriers.Summary.Contains($"none open to you · {theatre}"), $"{theatre} / {carriers.Summary}");
        if (!carriers.Expanded)
            carriers.ToggleCommand.Execute(null);
        ShipyardRow carrier = carriers.Rows.First();
        Assert.True(!carrier.Asked.Open && carrier.Lock == $" · {carrier.Asked.Barred}" && carrier.Asked.Barred.StartsWith("Asked for from ") && Math.Abs(carrier.Opacity - 0.55f) < 0.001
                    && carrier.Tip.StartsWith(carrier.Asked.Barred), $"a carrier greyed with its reason: {carrier.Lock}");
        ShipyardRow locked = rows.First(r => !r.Asked.Open && r.Asked.Barred == null);
        // ((1.0.1: the rank given) The rank that opens it, not its points.)
        Assert.True(locked.Lock == $" · needs {locked.Asked.NeedsRank}" && Math.Abs(locked.Opacity - 0.55f) < 0.001 && locked.Tip.StartsWith("Opens at"), locked.Lock);
        Assert.True(model.Groups.All(g => g.Summary.Contains("open to you")), model.Groups[0].Summary);
        ShipyardRow open = rows.First(r => r.Asked.Open && !r.ServiceFull);
        Assert.True(open.Days == "8 h" && open.Cost == $"{open.Asked.Cost:N0}" && open.Lock == "", $"a row: {open.Cost} {open.Days}");

        // His navy only: the other navies' switches closed.
        int own = model.Nations.FindIndex(n => n.On);
        Assert.True(own > 0 && model.Nations.Where((n, i) => i != own).All(n => !n.Command.CanExecute(null) && n.Tip.StartsWith("Other navies' classes open at ")), $"the nation lock ({own})");

        // The detail: ARRIVES for Join at; REQUEST for ORDER.
        Select(model, open);
        // (His fleet's nearest port, said so: Admiralty.RequestPort.)
        Assert.True(Line(model, "ARRIVES")?.StartsWith("In 8 h at your fleet's nearest port: ") == true && Line(model, "BUILD") == null, Line(model, "ARRIVES"));
        Assert.True(model.YardChoicesVisibility == Visibility.Collapsed && model.SquadronChoicesVisibility == Visibility.Collapsed && model.CountsVisibility == Visibility.Collapsed, "no Join at");
        Assert.True(model.CanOrder && !model.OrderPlain && model.OrderText == $"REQUEST · {open.Asked.Cost:N0} pts" && model.OrderTip == $"Asked of {Career.SuperiorName(state)}: he answers at once", $"{model.OrderText} / {model.OrderTip}");
        int points = state.PointsOf(state.PlayerSideId);
        Assert.True(model.Header[0].Key == "AFTER THIS REQUEST" && model.Header[0].Value == ShipyardList.Points(points - open.Asked.Cost) && model.Header[1].Key == "ASKED FOR" && model.Header[1].Value == "0"
                    && model.Header[1].Sub == "none under way" && model.Header[2].Key == "OPEN TO YOU", $"{model.Header[0].Value}, {model.Header[1].Sub}");
        Assert.True(model.Building.Count == 0 && model.NothingVisibility == Visibility.Visible, "nothing asked for");
        // A ship's one loadout, as she comes.
        if (model.Loadouts.Count > 0)
            Assert.True(model.Loadouts.Count == 1 && model.Loadouts[0].Chosen && model.Loadouts[0].Name.EndsWith(" · in service"), model.Loadouts[0].Name);

        // ((Item 17) A carrier: never to be asked for at his post.)
        Select(model, carrier);
        Assert.True(!model.CanOrder && model.OrderText == carrier.Asked.Barred.ToUpperInvariant() && Line(model, "NOT AT YOUR POST") == carrier.Asked.Barred, model.OrderText);
        Assert.True(sim.Admiralty.Ask(carrier.Asked).Refused != null, "and refused if asked");
        // Above his record: not to be asked for.
        Select(model, locked);
        Assert.True(!model.CanOrder && model.OrderText == $"NEEDS {locked.Asked.NeedsRank.ToUpperInvariant()}" && Line(model, "NOT YET").StartsWith($"opens at {locked.Asked.NeedsRank} ({locked.Asked.NeedsPoints:N0} promotion points); you have"), model.OrderText);
        Idle(model, pictures, "a Captain's window");
        NothingLogged("a Captain's window");
    }

    public static void AnAirBaseAsksForAircraft()
    {
        CampaignSim sim = NewSim(CommandLevel.Base);
        CampaignState state = sim.State;
        var pictures = new Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        Ticks(model, 2);
        Assert.True(ShownTabs(model).SequenceEqual(new[] { "Aircraft" }) && model.Tabs.Items[1].On, $"an air base's tabs: {string.Join(",", ShownTabs(model))}");
        Assert.True(Rows(model).Count > 0 && Rows(model).All(r => r.Asked.Aircraft && r.Cost.EndsWith(" each")), "aircraft rows");
        ShipyardRow row = Rows(model).First(r => r.Asked.Open);
        Select(model, row);
        Assert.True(Line(model, "ARRIVES")?.StartsWith("In 8 h at your airfield: ") == true, Line(model, "ARRIVES"));
        Assert.True(model.CountsVisibility == Visibility.Visible && model.Counts.Single(c => c.On).Name == "4", "How many: 4");
        int each = sim.Shipyards.CostOf(row.Asked.Entry);
        Assert.True(model.OrderText == $"REQUEST · {each * 4:N0} pts" && model.DetailName.StartsWith("4 × "), model.OrderText);
        model.Counts.Single(c => c.Name == "2").Command.Execute(null);
        Assert.True(model.OrderText == $"REQUEST · {each * 2:N0} pts" && model.DetailName.StartsWith("2 × "), $"2 aircraft: {model.OrderText}");
        Idle(model, pictures, "an air base's window");
        // Granted: the flight of two, paid for two.
        int points = state.PointsOf(state.PlayerSideId);
        model.OrderCommand.Execute(null);
        Assert.True(model.SuperiorAnswer.Verdict == "APPROVED" && state.PointsOf(state.PlayerSideId) == points - each * 2 && state.BuildOrders.Any(o => o.Requested && o.Count == 2), model.SuperiorAnswer.Verdict);
        Assert.True(model.SuperiorAnswer.Subject.StartsWith("YOUR REQUEST FOR 2 "), model.SuperiorAnswer.Subject);
        NothingLogged("an air base's window");
    }

    public static void ASectorAsksForBoth()
    {
        CampaignSim sim = NewSim(CommandLevel.Sector);
        var pictures = new Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        Ticks(model, 2);
        Assert.True(ShownTabs(model).SequenceEqual(new[] { "Ships", "Aircraft", "Amphibious" }), $"a sector's tabs: {string.Join(",", ShownTabs(model))}");
        Assert.True(model.Nations.All(n => n.Command.CanExecute(null)) && model.Nations[0].On, "any nation of his side");
        model.Tabs.Items[2].Command.Execute(null);
        Ticks(model, 1);
        Assert.True(Rows(model).Count > 0 && model.Groups.All(g => g.Title == "Amphibious" || g.Rows.All(r => sim.Invasions.LiftOf(new Hull { UnitIni = r.Asked.Unit }) > 0)), "the amphibious tab");
        model.Tabs.Items[1].Command.Execute(null);
        Ticks(model, 1);
        ShipyardRow row = Rows(model).First(r => r.Asked.Open);
        Select(model, row);
        Assert.True(Line(model, "ARRIVES")?.Contains("airfield") == true, Line(model, "ARRIVES"));
        Idle(model, pictures, "a sector's window");
        NothingLogged("a sector's window");
    }

    // The theatre's post and Theatre Commander: ORDER and Join at, as ever; and a promotion across the line changes the window under it.
    public static void TheTheatreIsUnchangedAndAPromotionCrossesTheLine()
    {
        CampaignSim sim = NewSim(CommandLevel.Theatre);
        CampaignState state = sim.State;
        var pictures = new Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        Ticks(model, 2);
        Assert.True(ShownTabs(model).Count == 3 && model.BuildHead == "BUILD" && model.RequestsTitle == "Requisitions" && model.NothingText == "Nothing on order." && model.CancelNoteVisibility == Visibility.Visible, "the theatre's window");
        Assert.True(model.Header.Context == "New ships and aircraft · paid when ordered, they join where JOIN AT says" && model.OrderText.StartsWith("ORDER · ") && Line(model, "BUILD") != null && Line(model, "ARRIVES") == null, model.OrderText);
        Assert.True(model.Groups.Any(g => g.Title == "Carriers"), "carriers listed");

        // Relieved to a task force: the same window asks.
        CommandNode ship = state.Command.Nodes.First(n => n.Level == CommandLevel.TaskForce && state.TaskForces.Any(t => t.Id == n.MoverId && t.Ships.Count > 1 && t.Convoy == null && state.IsPlayerSide(t.SideId)));
        state.CareerProgress.Rank = 0;
        Assert.True(Career.SetPlayerNode(state, ship, tell: false) == null, "(relieved)");
        Ticks(model, 2);
        // ((1.0.1 package 5, item 17) Its carriers still listed, greyed: never to be asked for at a task force.)
        Assert.True(model.BuildHead == "ARRIVES" && ShownTabs(model).FirstOrDefault() == "Ships" && model.Groups.Where(g => g.Title == "Carriers").All(g => g.Rows.All(r => !r.Asked.Open && r.Asked.Barred != null)),
                    $"{model.OrderText}; {string.Join(",", ShownTabs(model))}");
        NothingLogged("across the line");
    }

    // ---- The answers ----

    public static void TheSuperiorsFourAnswers()
    {
        // Approved.
        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        var pictures = new Pictures(sim.Catalog);
        var model = new ProcurementViewModel(sim, pictures);
        Ticks(model, 2);
        ShipyardRow row = Rows(model).First(r => r.Asked.Open && !r.ServiceFull);
        Select(model, row);
        int points = state.PointsOf(state.PlayerSideId);
        string post = (Career.SuperiorNode(state)?.Commander ?? Career.SuperiorName(state)).ToUpperInvariant();
        model.OrderCommand.Execute(null);
        PlanAnswer answer = model.SuperiorAnswer;
        Assert.True(answer.Visibility == Visibility.Visible && answer.Verdict == "APPROVED" && answer.Head == $"{post}'S ANSWER" && answer.When.StartsWith("at once, ") && answer.Lines.Count > 0
                    && answer.Lines.All(l => l == l.ToUpperInvariant() && char.IsDigit(l[0])) && answer.Subject.StartsWith("YOUR REQUEST FOR A") && answer.Priority.StartsWith("P ") && answer.To.Length > 0, $"approved: {answer.Subject} / {string.Join(" ", answer.Lines)}");
        Assert.True(answer.VerdictBrush == AdmiraltyViewModel.Good, "in the good colour");
        Assert.True(state.PointsOf(state.PlayerSideId) == points - row.Asked.Cost && model.Building.Count == 1 && model.Building[0].CancelVisibility == Visibility.Collapsed && model.NothingVisibility == Visibility.Collapsed
                    && model.Building[0].Status.Contains("in 8 h at "), $"the request under way: {model.Building[0].Status}");
        Assert.True(model.Header[0].Key == "AFTER THE REQUEST" && model.Header[0].Value == ShipyardList.Points(state.PointsOf(state.PlayerSideId)) && model.Header[1].Value == "1" && model.Header[1].Sub.EndsWith("in 8 h"), $"{model.Header[0].Key} {model.Header[1].Sub}");
        Assert.True(!model.CanOrder && model.OrderText == "ONE REQUEST AT A TIME" && model.OrderTip.StartsWith("One request at a time"), model.OrderText);
        Idle(model, pictures, "a request under way");
        // Another class chosen: the answer put away.
        Select(model, Rows(model).First(r => r.Asked.Open && r != Rows(model).First(s => s.Selected)));
        Assert.True(answer.Visibility == Visibility.Collapsed, "the answer put away");
        NothingLogged("approved");

        // Delayed: an enemy near the port.
        CampaignSim late = NewSim(CommandLevel.TaskForce);
        late.Shipyards.Threatened = (s, p) => true;
        var lateModel = new ProcurementViewModel(late, new Pictures(late.Catalog));
        Ticks(lateModel, 2);
        Select(lateModel, Rows(lateModel).First(r => r.Asked.Open && !r.ServiceFull));
        lateModel.OrderCommand.Execute(null);
        Assert.True(lateModel.SuperiorAnswer.Verdict == "DELAYED" && lateModel.SuperiorAnswer.VerdictBrush == AdmiraltyViewModel.Strained && lateModel.Building[0].Status.Contains("in 16 h"), lateModel.Building[0].Status);
        NothingLogged("delayed");

        // Refused: no points and nothing cheaper; the words on the button, but his superior can still be asked.
        CampaignSim broke = NewSim(CommandLevel.TaskForce);
        broke.State.Points[broke.State.PlayerSideId] = 0;
        var brokeModel = new ProcurementViewModel(broke, new Pictures(broke.Catalog));
        Ticks(brokeModel, 2);
        ShipyardRow dear = Rows(brokeModel).First(r => r.Asked.Open && !r.ServiceFull);
        Select(brokeModel, dear);
        Assert.True(brokeModel.CanOrder && brokeModel.OrderPlain && brokeModel.OrderText == $"NOT ENOUGH POINTS ({dear.Asked.Cost:N0} needed)", brokeModel.OrderText);
        brokeModel.OrderCommand.Execute(null);
        Assert.True(brokeModel.SuperiorAnswer.Verdict == "NOT APPROVED" && brokeModel.SuperiorAnswer.VerdictBrush == AdmiraltyViewModel.WarnText && brokeModel.Building.Count == 0 && brokeModel.OfferVisibility == Visibility.Collapsed, brokeModel.SuperiorAnswer.Verdict);
        NothingLogged("refused");
    }

    // The counter-offer: his points short of the dearer class; ACCEPT THE <class> grants the cheaper, NO THANKS walks away at no cost.
    public static void TheCounterOfferIsTakenOrLeft()
    {
        (CampaignSim Sim, ProcurementViewModel Model, RequestClass Dear, RequestClass Cheap) Setup()
        {
            CampaignSim s = NewSim(CommandLevel.TaskForce);
            Promotions.TestGivePoints(s.State, Awards.PromotionPoints[Awards.PromotionPoints.Length - 1]);
            List<RequestClass> open = s.Admiralty.RequestList(false).Where(c => c.Open).ToList();
            var pair = open.GroupBy(c => c.Role).Where(g => g.Select(c => c.Cost).Distinct().Count() > 1).Select(g => g.OrderBy(c => c.Cost).ToList()).First();
            var m = new ProcurementViewModel(s, new Pictures(s.Catalog));
            s.State.Points[s.State.PlayerSideId] = pair[pair.Count - 1].Cost - 1;
            Ticks(m, 2);
            return (s, m, pair[pair.Count - 1], pair[pair.Count - 2].Cost < pair[pair.Count - 1].Cost ? pair[pair.Count - 2] : pair[0]);
        }

        var (sim, model, dear, cheap) = Setup();
        int points = sim.State.PointsOf(sim.State.PlayerSideId);
        Select(model, Rows(model).Single(r => r.Asked.Unit == dear.Unit));
        Assert.True(model.CanOrder && model.OrderPlain, $"(asked though short: {model.OrderText})");
        model.OrderCommand.Execute(null);
        Assert.True(model.SuperiorAnswer.Verdict == "COUNTER-OFFER" && model.OfferVisibility == Visibility.Visible && model.AcceptText.StartsWith("ACCEPT THE ") && model.AcceptText.EndsWith(" pts") && !model.AcceptText.Contains(" class"), model.AcceptText);
        Assert.True(sim.State.PointsOf(sim.State.PlayerSideId) == points && model.Building.Count == 0, "nothing granted yet");
        model.NoThanksCommand.Execute(null);
        Assert.True(model.SuperiorAnswer.Visibility == Visibility.Collapsed && model.OfferVisibility == Visibility.Collapsed && sim.State.PointsOf(sim.State.PlayerSideId) == points && model.Building.Count == 0, "NO THANKS: walked away at no cost");

        model.OrderCommand.Execute(null);
        RequestClass offered = model.AskedNow;
        Assert.True(model.OfferVisibility == Visibility.Visible, "(offered again)");
        model.AcceptOfferCommand.Execute(null);
        Assert.True(model.SuperiorAnswer.Verdict == "APPROVED" && model.OfferVisibility == Visibility.Collapsed && model.Building.Count == 1 && sim.State.BuildOrders.Any(o => o.Requested && o.Cost == points - sim.State.PointsOf(sim.State.PlayerSideId)), $"accepted: {model.SuperiorAnswer.Verdict}");
        Assert.True(model.AskedNow.Unit != dear.Unit && Rows(model).Single(r => r.Selected).Asked.Unit == model.AskedNow.Unit, "the class offered selected");
        NothingLogged("the counter-offer");
    }

    // A class at its limit: the words on the button; asked, the superior refuses or offers something.
    public static void AFullClassCanStillBeAskedFor()
    {
        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        var model = new ProcurementViewModel(sim, new Pictures(sim.Catalog));
        Ticks(model, 2);
        // (A class brought to its limit; the shared definition put back.)
        CatalogueEntry limited = Rows(model).First(r => r.Asked.Open && r.Asked.Entry?.Limit != null).Asked.Entry;
        int? was = limited.limit;
        limited.limit = 0;
        try
        {
            model = new ProcurementViewModel(sim, new Pictures(sim.Catalog));
            Ticks(model, 2);
            ShipyardRow full = Rows(model).First(r => r.Asked.Entry == limited);
            Assert.True(full.ServiceFull, "(full)");
            Select(model, full);
            Assert.True(model.CanOrder && model.OrderPlain && model.OrderText == $"ALL {full.Asked.Entry.Limit} IN SERVICE" && Line(model, "IN SERVICE").StartsWith("All "), model.OrderText);
            model.OrderCommand.Execute(null);
            Assert.True(model.SuperiorAnswer.Verdict == "NOT APPROVED" || model.SuperiorAnswer.Verdict == "COUNTER-OFFER", model.SuperiorAnswer.Verdict);
        }
        finally
        {
            limited.limit = was;
        }
        NothingLogged("a full class");
    }

    // A rule's refusal, no superior's words: under the pane.
    public static void WhatMayNotBeAskedIsSaidUnderThePane()
    {
        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        var model = new ProcurementViewModel(sim, new Pictures(sim.Catalog));
        Ticks(model, 2);
        Select(model, Rows(model).First(r => r.Asked.Open));
        sim.State.BuildOrders.Add(new BuildOrder { Id = sim.State.NextId(), SideId = sim.State.PlayerSideId, UnitIni = model.AskedNow.Unit, Requested = true, Days = 1, Ordered = sim.State.Now, Started = sim.State.Now, YardId = sim.State.Definition.bases[0].id, Cost = 1 });
        model.OrderCommand.Execute(null);
        Assert.True(model.Message.StartsWith("One request at a time") && model.SuperiorAnswer.Visibility == Visibility.Collapsed, model.Message);
        NothingLogged("a rule's refusal");
    }

    // ---- The window laid out ----

    public static void TheWindowLaysOutAsking()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("ShipyardWindow.xaml"), Read);
        foreach (var (width, height) in Layout.WindowSizes)
        {
            CampaignSim sim = NewSim(CommandLevel.Sector);
            var model = new ProcurementViewModel(sim, new Pictures(sim.Catalog));
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Ticks(model, 2);
            Layout.Settle(view, root, ref time);
            Layout.Check(root, $"asking at {width} x {height}");
            // Answered: his card on the pane, whole.
            Select(model, Rows(model).OrderByDescending(r => r.Name.Length).First(r => r.Asked.Open && !r.ServiceFull));
            model.OrderCommand.Execute(null);
            Ticks(model, 1);
            Layout.Settle(view, root, ref time);
            string at = $"answered at {width} x {height}";
            Layout.Check(root, at);
            Assert.True(model.SuperiorAnswer.Visibility == Visibility.Visible, $"{at}: (the card up)");
            TextBlock head = Layout.Descendants(root).OfType<TextBlock>().First(t => Layout.Shown(t) && t.Text == model.SuperiorAnswer.Head);
            Assert.True(head.ActualWidth > 40, $"{at}: the answer's head");
            NothingLogged(at);

            // A counter-offer of the longest name there is: both buttons whole on the screen.
            Promotions.TestGivePoints(sim.State, Awards.PromotionPoints[Awards.PromotionPoints.Length - 1]);
            sim.State.BuildOrders.RemoveAll(o => o.Requested);
            Ticks(model, 2);
            List<ShipyardRow> open = Rows(model).Where(r => r.Asked.Open && !r.Asked.Aircraft).ToList();
            ShipyardRow dear = open.GroupBy(r => r.Asked.Role).Where(g => g.Select(r => r.Asked.Cost).Distinct().Count() > 1).SelectMany(g => g.OrderByDescending(r => r.Asked.Cost).Take(1)).OrderByDescending(r => r.Name.Length).First();
            sim.State.Points[sim.State.PlayerSideId] = dear.Asked.Cost - 1;
            Ticks(model, 2);
            Select(model, Rows(model).Single(r => r.Asked.Unit == dear.Asked.Unit));
            model.OrderCommand.Execute(null);
            Ticks(model, 1);
            Layout.Settle(view, root, ref time);
            string offered = $"a counter-offer at {width} x {height}";
            Assert.True(model.SuperiorAnswer.Verdict == "COUNTER-OFFER", $"{offered}: {model.SuperiorAnswer.Verdict}");
            Layout.Check(root, offered);
            Button accept = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.AcceptOfferCommand), no = Layout.Descendants(root).OfType<Button>().Single(b => b.Command == model.NoThanksCommand);
            ScrollViewer side = Layout.Descendants(root).OfType<ScrollViewer>().Single(s => s.Name == "ShipyardSideScroll");
            double right = side.TranslatePoint(new Point(side.ActualWidth, 0), root).X;
            Assert.True(accept.TranslatePoint(new Point(accept.ActualWidth, 0), root).X <= right + 0.5 && no.ActualWidth > 40 && no.TranslatePoint(new Point(0, 0), root).X >= side.TranslatePoint(new Point(0, 0), root).X,
                        $"{offered}: the buttons ({model.AcceptText})");
            NothingLogged(offered);
        }
    }

    // ---- Air cover ----

    private static TaskForce OwnGroup(CampaignSim sim)
    {
        CampaignState state = sim.State;
        TaskForce group = state.TaskForces.First(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && Career.Commands(state, t));
        sim.Orders.Sortie(group);
        group.Route.Clear();
        return group;
    }

    public static void AirCoverButtonStates()
    {
        // Not in Theatre Commander.
        var catalog = SnapshotCatalog.Load(1985);
        var theatre = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        TaskForce anyGroup = theatre.State.TaskForces.First(t => theatre.State.IsPlayerSide(t.SideId) && t.Ships.Count > 0);
        Assert.True(new AirCoverAsk(theatre, anyGroup).ButtonVisibility == Visibility.Collapsed, "Theatre Commander: none");

        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        TaskForce group = OwnGroup(sim);
        var ask = new AirCoverAsk(sim, group);
        Assert.True(ask.ButtonVisibility == Visibility.Visible && ask.RunningVisibility == Visibility.Collapsed && ask.Text == "Ask for air cover" && ask.Tip.StartsWith($"Ask {sim.Admiralty.SuperiorTitle()} for fighters over this group for 12 hours"), ask.Tip);
        // Another's group: none.
        TaskForce other = state.TaskForces.First(t => state.IsPlayerSide(t.SideId) && t.Convoy == null && t.Ships.Count > 0 && !Career.Commands(state, t));
        Assert.True(new AirCoverAsk(sim, other).ButtonVisibility == Visibility.Collapsed, "another commander's group: none");
        // Idle: nothing made.
        int builds = ask.Builds;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 8; i++)
            ask.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(ask.Builds == builds && bytes == 0, $"idle: {ask.Builds - builds} builds, {bytes} bytes");

        // Refused: nothing of ours reaches him: his superior's one line, the button stays.
        state.Squadrons.RemoveAll(q => q.SideId == state.PlayerSideId);
        ask.AskCommand.Execute(null);
        Assert.True(ask.ButtonVisibility == Visibility.Visible && ask.SaidVisibility == Visibility.Visible && ask.SaidWho == $"{sim.Admiralty.SuperiorTitle()}: " && ask.SaidLine.StartsWith("“") && ask.SaidLine.EndsWith("”"), ask.SaidLine);
        Assert.True(group.AirCoverUntil <= state.Now, "(no cover)");
        NothingLogged("air cover refused");

        // Granted: running.
        CampaignSim covered = NewSim(CommandLevel.TaskForce);
        TaskForce mine = OwnGroup(covered);
        var running = new AirCoverAsk(covered, mine);
        running.AskCommand.Execute(null);
        Assert.True(mine.AirCoverUntil > covered.State.Now, "(granted)");
        string clock = TimeText.Clock(mine.AirCoverUntil);
        Assert.True(running.RunningVisibility == Visibility.Visible && running.ButtonVisibility == Visibility.Collapsed && running.Text == $"Air cover until {clock.TrimEnd('Z')}" && running.Tip == $"Fighters are over this group until {clock}"
                    && running.Until == $"Until {clock}" && running.SaidVisibility == Visibility.Collapsed, running.Text);
        // It ends by itself.
        covered.State.Now = mine.AirCoverUntil.AddMinutes(1);
        running.Refresh();
        Assert.True(running.ButtonVisibility == Visibility.Visible && running.RunningVisibility == Visibility.Collapsed && running.Until == "", "over");
        NothingLogged("air cover granted");
    }

    // ---- The temporary ship ----

    public static void TheTemporaryShipHasHerTagAndHerParagraphs()
    {
        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        BaseDefinition port = state.Definition.bases.First(b => state.OwnerOf(b.id) == state.PlayerSideId && b.kind != BaseKind.AirBase);
        var operation = new AdmiraltyOperation { Id = state.NextId(), SideId = state.PlayerSideId, Name = "GRANITE", Status = OrderStatus.Active, Offered = state.Now };
        state.Operations.Add(operation);
        RequestClass lent = sim.Admiralty.RequestList(false).First(c => c.Open);
        TaskForce group = sim.Shipyards.Lend(lent.Unit, lent.Nation, port, operation.Id);
        Hull hull = group.Ships[0];
        string reserve = Career.SuperiorNode(state)?.Level == CommandLevel.Sector ? "the sector's" : "the fleet's";
        Assert.True(sim.Admiralty.LoanLine(hull) == $"until Operation GRANITE ends, then back to {reserve} reserve", sim.Admiralty.LoanLine(hull));
        Assert.True(sim.Admiralty.LoanLine(group.Ships[0]) != null && sim.Admiralty.LoanLine(new Hull()) == null, "one not lent: none");

        // The paper.
        Briefing paper = OrderBriefing.Of(sim, operation);
        List<string> lines = paper.Sections.First(s => s.Title == "EXECUTION").Lines;
        Assert.True(lines.Any(l => l.StartsWith("Attached for this operation: ") && l.Contains($", now at {port.name}, yours to order from receipt.") && l.Contains(Hull.ShortName(hull.Name).ToUpperInvariant())), string.Join(" | ", lines));
        Assert.True(lines.Any(l => l.StartsWith("I can spare you the ") && l.EndsWith("for this one; she goes back when it is done.")), string.Join(" | ", lines));
        // Not on another's paper, nor outside Career.
        var another = new AdmiraltyOperation { Id = state.NextId(), SideId = state.PlayerSideId, Name = "OTHER", Status = OrderStatus.Active, Offered = state.Now };
        state.Operations.Add(another);
        Assert.True(!OrderBriefing.Of(sim, another).Sections.SelectMany(s => s.Lines).Any(l => l.StartsWith("Attached")), "no ship, no paragraph");

        // The panel: its card's tag, bound to the real ViewModel's text (read from the source: the panel's view model needs the game).
        string xaml = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Details", "TaskForceDetails.xaml"));
        string model = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Details", "TaskForceDetailsViewModel.cs"));
        Assert.True(xaml.Contains("Text=\"TEMPORARY\"") && xaml.Contains("{Binding Temporary}") && xaml.Contains("{Binding TemporaryVisibility}") && model.Contains("Temporary = _sim.Admiralty.LoanLine(ship)"), "the tag on her card");
        NothingLogged("the temporary ship");
    }

    // The panel's Ask for air cover: every binding a public member; the Overview line and its colour.
    public static void TheTaskForcePanelBindsAirCover()
    {
        string xaml = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Details", "TaskForceDetails.xaml"));
        foreach (string name in System.Text.RegularExpressions.Regex.Matches(xaml, @"\{Binding AirCover\.(\w+)").Select(m => m.Groups[1].Value).Distinct())
            Assert.True(typeof(AirCoverAsk).GetProperty(name, BindingFlags.Public | BindingFlags.Instance) != null, $"AirCover.{name}");
        foreach (string needed in new[] { "AirCover.ButtonVisibility", "AirCover.RunningVisibility", "AirCover.SaidVisibility", "AirCover.SaidWho", "AirCover.SaidLine", "AirCover.AskCommand", "AirCover.Text" })
            Assert.True(xaml.Contains($"{{Binding {needed}}}"), needed);
        string model = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Details", "TaskForceDetailsViewModel.cs"));
        Assert.True(model.Contains("public AirCoverAsk AirCover") && model.Contains("Label = \"Air cover\", Lead = AirCover.Until"), "the Overview's line");
    }

    // ---- The end of the war ----

    private static void TermsWon(CampaignSim sim)
    {
        WarEnding.TestTalks(sim.State, 150, 20);
        WarEnding.Update(sim.State);
        Assert.True(WarEnding.Accept(sim.State) == null, "(accepted)");
    }

    public static void TheEndOfTheWarHasYourCareerBuiltOnce()
    {
        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        CareerState career = state.CareerProgress;
        ServiceRecord service = state.Service;
        service.Battles = 14;
        service.ShipsSunk = 31;
        service.AircraftDowned = 74;
        service.ShipsLost = 6;
        service.AircraftLost = 22;
        career.RequestPoints = 1860;
        career.HighestRank = 3;
        service.Events.Add(new ServiceEvent { At = state.Now, Kind = "promotion", Text = "Promoted" });
        service.Events.Add(new ServiceEvent { At = state.Now, Kind = "promotion", Text = "Promoted" });
        service.Events.Add(new ServiceEvent { At = state.Now, Kind = "relief", Text = "Relieved" });
        TermsWon(sim);
        var portrait = new BitmapImage();
        int asked = 0, ended = 0, closed = 0;
        (double, double) room = (1800, 960);
        var model = new VictoryViewModel(sim, new PaperPictures(), (a, s) => null, () => room, () => closed++, () =>
        {
            asked++;
            return portrait;
        }, () => ended++);
        string Fact(string label) => model.CareerFacts.Concat(model.CareerFigures).Single(f => f.Label == label).Value;
        Assert.True(model.CareerVisibility == Visibility.Visible && model.CareerPortrait == portrait && model.CareerPortraitVisibility == Visibility.Visible && asked == 1, "the block, with his portrait");
        Assert.True(model.CareerName == PlayerCommander.Title(state) && Fact("FINAL RANK") == PlayerCommander.RankName(state) && Fact("HIGHEST") != Fact("FINAL RANK"), $"{Fact("FINAL RANK")} / {Fact("HIGHEST")}");
        Assert.True(Fact("PROMOTED") == "twice" && Fact("RELIEVED") == "once" && Fact("DECLINED") == "never", $"{Fact("PROMOTED")} {Fact("RELIEVED")} {Fact("DECLINED")}");
        Assert.True(Fact("COMMAND") == "14 battles · 31 ships, 74 aircraft sunk or shot down" && Fact("LOST") == "6 ships, 22 aircraft", Fact("COMMAND"));
        Assert.True(Fact("POINTS") == $"{Promotions.Points(state):N0} promotion points · 1,860 in requests", Fact("POINTS"));
        Assert.True(Fact("LAST POST").Length > 0 && model.CareerClosing.Length > 10 && model.CareerClosing == model.CareerClosing.ToUpperInvariant() && model.CareerSigned.Length > 0, $"{model.CareerClosing} / {model.CareerSigned}");

        // The choice.
        Assert.True(model.MainText == "CONTINUE THE AFTERMATH" && model.SecondText == "END THE CAMPAIGN" && model.SecondVisibility == Visibility.Visible && model.SecondTip == "Back to the main menu; your last save is kept", model.SecondText);
        Assert.True(model.Note == "The war is over. Carry on in its aftermath, or end the campaign here." && model.NoteTip.Contains("End: back to the main menu, your last save kept."), model.NoteTip);
        model.SecondCommand.Execute(null);
        model.MainCommand.Execute(null);
        Assert.True(ended == 1 && closed == 1, "each does its own");

        // Built once: nothing recomputed on a refresh, nothing allocated.
        service.Battles = 99;
        model.Refresh();
        Assert.True(Fact("COMMAND").StartsWith("14 battles") && asked == 1, "made once, as the page opened");
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 40; i++)
            model.Refresh();
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(bytes == 0 && model.Builds == 0, $"idle: {bytes} bytes");
        NothingLogged("your career");

        // Theatre Commander: no block, but the choice.
        var catalog = SnapshotCatalog.Load(1985);
        var plain = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = true }), Nav, catalog);
        plain.Weather.Sample = (p, utc) => default;
        TermsWon(plain);
        var theatre = new VictoryViewModel(plain, new PaperPictures(), (a, s) => null, () => room, () => { }, () => null, () => { });
        Assert.True(theatre.CareerVisibility == Visibility.Collapsed && theatre.CareerFacts.Count == 0 && theatre.SecondText == "END THE CAMPAIGN", "Theatre Commander: the choice alone");
        NothingLogged("Theatre Commander's end");
    }

    public static void TheEndOfTheWarLaysOutWithYourCareer()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string file) => Directory.GetFiles(ui, file, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("Victory.xaml"), Read);
        foreach (var (width, height) in new[] { (1400.0, 930.0), (1100.0, 538.0) })
        {
            CampaignSim sim = NewSim(CommandLevel.TaskForce);
            TermsWon(sim);
            var model = new VictoryViewModel(sim, new PaperPictures(), (a, s) => null, () => (width, height), () => { }, () => null, () => { });
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = model;
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            Layout.Settle(view, root, ref time);
            string at = $"the end at {width} x {height}";
            Layout.Check(root, at);
            List<Button> buttons = Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).ToList();
            Assert.True(buttons.Count == 2 && buttons.Select(b => (string)b.Content).SequenceEqual(new[] { "END THE CAMPAIGN", "CONTINUE THE AFTERMATH" })
                        && buttons.All(b => b.TranslatePoint(new Point(b.ActualWidth, 0), root).X <= width + 0.5), $"{at}: {string.Join(", ", buttons.Select(b => b.Content))}");
            Assert.True(Layout.Descendants(root).OfType<TextBlock>().Any(t => t.Text == "Your career" && Layout.Shown(t)), $"{at}: the heading");
            NothingLogged(at);
        }
    }

    // ---- The strip, the top bar, the Command tab ----

    // (1.0.1 package 5: the promotion figures and bars read the table, the line NextOfferAt) The Career panel's and the top
    // bar's next figure and bar both from Promotions.Bar (Core's CareerOrdersTests.ThePromotionBarShowsTheRealNextFigure), no raw table left.
    public static void ThePromotionBarsReadTheRealNextFigure()
    {
        string panel = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Honours", "CareerPanelViewModel.cs"));
        string bar = File.ReadAllText(Path.Combine(Repo, "src", "UI", "TopBar", "TopBarViewModel.cs"));
        foreach (var (name, text) in new[] { ("the Career panel", panel), ("the top bar", bar) })
            Assert.True(text.Contains("Promotions.Bar(state, rank, nextRank, table)") && !text.Contains("int from = Awards.PromotionPoints"), $"{name}: by Promotions.Bar");

        var state = NewSim(CommandLevel.TaskForce).State;
        state.CareerProgress.PromotionPoints = 2;
        int need = Awards.Next(state).Value.Points;
        Assert.True(need == 150, $"need was {need}");
        Assert.True(Promotions.Bar(state, 0, 1, need) == (0, 150), "scaled bar");
        state.CareerProgress.NextOfferAt = 310;
        Assert.True(Promotions.Bar(state, 0, 1, need) == (160, 310), "delayed bar");

        var setupSrc = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Start", "CareerSetupViewModel.cs"));
        Assert.True(setupSrc.Contains("PromotionDays = _options.PromotionDays"), "Setup missing PromotionDays = _options.PromotionDays");
        Assert.True(setupSrc.Contains("PromotionPoints = _options.PromotionPoints"), "Setup missing PromotionPoints = _options.PromotionPoints");
        var sessionSrc = File.ReadAllText(Path.Combine(Repo, "src", "Game", "Session", "CampaignSession.cs"));
        Assert.True(sessionSrc.Contains("PromotionDays = options.PromotionDays"), "Session missing PromotionDays = options.PromotionDays");
        Assert.True(sessionSrc.Contains("PromotionPoints = options.PromotionPoints"), "Session missing PromotionPoints = options.PromotionPoints");
    }

    public static void TheStripAndTheTopBarNoLongerLock()
    {
        string strategy = File.ReadAllText(Path.Combine(Repo, "src", "UI", "Strategy", "StrategyViewModel.cs"));
        string bar = File.ReadAllText(Path.Combine(Repo, "src", "UI", "TopBar", "TopBarViewModel.cs"));
        Assert.True(strategy.Contains("ask your superior for new ships and aircraft") && !strategy.Contains("opens at {YardRank") && !strategy.Contains("Career.ShipyardRefused"), "the strip's button");
        Assert.True(bar.Contains("what your requests are paid with") && !bar.Contains("yours from") && !bar.Contains("_yardOpen") && bar.Contains("Open(s => s.ShipyardOpen = !s.ShipyardOpen));"), "the top bar's YARD");
        // Nowhere a word of Vice Admiral opening the shipyard.
        foreach (string text in new[] { strategy, bar })
            Assert.True(!text.Contains("opens at Vice") && !text.Contains("from Vice Admiral"), "no word of Vice Admiral");
    }

    public static void AShipUnderACaptainsPostIsListed()
    {
        CampaignSim sim = NewSim(CommandLevel.TaskForce);
        CampaignState state = sim.State;
        CommandTree tree = state.Command;
        CommandNode post = tree.PlayerNode;
        RequestClass ship = sim.Admiralty.RequestList(false).First(c => c.Open);
        RequestResult answer = sim.Admiralty.Ask(ship);
        Assert.True(answer.Granted, answer.Reply);
        answer.Order.Started = state.Now.AddDays(-3);
        sim.Shipyards.Update();
        TaskForce arrived = state.TaskForces.Last(t => t.PortId == answer.Port.id && t.Ships.Count == 1 && t.Ships[0].UnitIni == ship.Unit);
        // ((For a captain, the ship is added to his task force so that he doesn't get two) Not a second task force under his post:
        // she sails to join his, her sector's meanwhile, and is listed there.)
        Assert.True(tree.NodeOf(arrived.Id)?.ParentId != post.Id && tree.Reinforcing.Contains(arrived.Id), "(joining his task force, not under his post)");
        var groups = new HashSet<int>(state.TaskForces.Select(t => t.Id));
        var below = tree.Nodes.ToLookup(n => n.ParentId);
        CommandNode sector = tree.SectorOf(tree.NodeOf(arrived.Id));
        List<CommandNode> units = CommandTree.UnitsUnder(below, groups, sector).ToList();
        Assert.True(units.Any(n => n.MoverId == arrived.Id), $"listed under her sector: {string.Join(", ", units.Select(n => n.Commander))}");
        NothingLogged("a ship under his post");
    }
}
