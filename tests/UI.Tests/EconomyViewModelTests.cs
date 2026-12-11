using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.UI.Kit;
using DynamicCampaignMod.UI.Strategy;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q1.6, the rule for every Q item) The real Economy window's view model over the real East Asia 1985 campaign (the
// game's unit data, its 1985 snapshot), new rules (the land war on) and classic: payments over two weeks paid by the campaign's own Economy,
// bases of our two or three nations, a base of ours lost to the enemy, a base a land front threatens. Opened, refreshed tick after tick while
// the campaign runs; the switch pressed both ways through its commands; inputs changed with the clock held (a payment made, a base lost, a
// base's income changed, a front threatening a base and no longer) and the texts follow; the next payment's line on a new clock minute only;
// idle ticks rebuild nothing; closed while the campaign runs on, reopened; no exception and nothing logged (Noesis's own log too). The window
// parsed and laid out by the game's Noesis both ways at its real bounds, 1100 x 560 and 1824 x 900; every binding of its XAML a public member of its model.
internal static class EconomyViewModelTests
{
    private sealed class Pictures : IFleetPictures
    {
        private readonly ImageSource _image = new BitmapImage();
        public int Flags;
        public (string Abbreviation, string Type, string Class) TypeOf(string unitIni) => ("", "", unitIni);
        public ImageSource Profile(string unitIni) => null;

        public ImageSource Flag(string nation)
        {
            Flags++;
            return nation == null ? null : _image;
        }

        public bool HasReference(string unitIni) => false;
        public void OpenReference(string unitIni) { }
    }

    private static CampaignDefinition _real;
    private static NavGrid _nav;
    private static CampaignDefinition Real => _real ??= CampaignDefinition.Load(TestPaths.Campaign("east_asia_1985"));
    private static NavGrid Nav => _nav ??= new NavGrid(Heightmap.Load(Real.bounds, TestPaths.Heightmap).Carve(Real.straits), Real.bounds);

    private static CampaignSim NewSim(bool newRules)
    {
        var catalog = SnapshotCatalog.Load(1985);
        var sim = new CampaignSim(StateFactory.Create(Real, catalog, new StartOptions { NewRules = newRules }), Nav, catalog);
        sim.Weather.Sample = (p, utc) => default;
        return sim;
    }

    private static void Run(CampaignSim sim, int minutes)
    {
        DateTime until = sim.State.Now.AddMinutes(minutes);
        for (int guard = 0; sim.State.Now < until && guard < 4000; guard++)
        {
            if (sim.State.PendingEngagement != null)
                TestWorld.Pass(sim);
            DateTime next = sim.State.Now.AddMinutes(4);
            sim.Advance(next < until ? next : until);
        }
        Assert.True(sim.State.Now >= until, $"(the campaign ran on to {until:HH:mm}: {sim.State.Now:HH:mm})");
    }

    // The next day's payment made by the campaign's own Economy (the clock put an hour past midnight; the land war's hour with it, so a run
    // after it catches up nothing).
    private static void PayNextDay(CampaignSim sim)
    {
        CampaignState state = sim.State;
        state.Now = sim.Economy.NextPayment.AddHours(1);
        if (state.Fronts?.Started == true)
            state.Fronts.SteppedThrough = new DateTime(state.Now.Year, state.Now.Month, state.Now.Day, state.Now.Hour, 0, 0, state.Now.Kind);
        sim.Economy.Update();
    }

    private static void Ticks(EconomyViewModel model, int n)
    {
        for (int i = 0; i < n; i++)
            model.Refresh();
    }

    private static void NothingLogged(string when)
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"{when}: logged {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(3))}");
    }

    private static string Enemy(CampaignState state) => WarEnding.EnemyOf(state, state.PlayerSideId);

    private static void Idle(EconomyViewModel model, string when)
    {
        int builds = model.Builds;
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        Ticks(model, 8);
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        Assert.True(model.Builds == builds, $"{when}: idle ticks rebuilt {model.Builds - builds} parts");
        Assert.True(bytes == 0, $"{when}: idle ticks made {bytes} bytes");
    }

    // What the test reads off the state itself, apart from the window's own code: the income of our held bases, those earning, the lost ones.
    private static int HeldIncome(CampaignState state) => state.Definition.bases.Where(b => state.OwnerOf(b.id) == state.PlayerSideId).Sum(b => b.income);
    private static int Earning(CampaignState state) => state.Definition.bases.Count(b => b.income > 0 && state.OwnerOf(b.id) == state.PlayerSideId);

    private static List<BaseDefinition> LostByHand(CampaignState state) =>
        state.Definition.bases.Where(b => WarWill.HomeSide(state, b) == state.PlayerSideId && state.OwnerOf(b.id) != null && state.OwnerOf(b.id) != state.PlayerSideId).ToList();

    private static List<IncomeRow> AllRows(EconomyViewModel model) => model.Groups.SelectMany(g => g.Rows).ToList();

    public static void TheRealWindowRunsOverALiveCampaign()
    {
        CampaignSim sim = NewSim(newRules: true);
        CampaignState state = sim.State;
        string us = state.PlayerSideId, them = Enemy(state);
        Assert.True(state.Fronts.Started, "(the land war runs: AT RISK shown)");
        Run(sim, 60);
        var pictures = new Pictures();
        var model = new EconomyViewModel(sim, pictures);

        // --- Opened: the header, the income by nation, the foot ---------------------------------------------------------------------------
        Ticks(model, 3);
        PanelHeader header = model.Header;
        Assert.True(header.Title == "Economy" && header.Context == "Points and income · paid every day at 00:00Z", $"the header: {header.Context}");
        Assert.True(header[0].Key == "TREASURY" && header[1].Key == "INCOME" && header[2].Key == "NEXT PAYMENT" && header[3].Key == "AT RISK" && header[4].Key == "",
                    $"the boxes: {string.Join(", ", header.Kpis.Select(k => k.Key))}");
        Assert.True(header[0].Value == $"{state.PointsOf(us):N0} pts", $"TREASURY: {header[0].Value}");
        Assert.True(sim.Economy.IncomePerDay(us) == HeldIncome(state) && header[1].Value == $"+{HeldIncome(state):N0} / day" && header[1].Sub == $"{Earning(state)} bases",
                    $"INCOME: {header[1].Value} / {header[1].Sub}");
        int minutes = (int)Math.Ceiling((sim.Economy.NextPayment - state.Now).TotalMinutes);
        Assert.True(header[2].Value == $"in {minutes / 60} h {minutes % 60:00} min" && header[2].Sub == "00:00Z", $"NEXT PAYMENT: {header[2].Value}");
        int threatened = state.Fronts.Threats.Count(t => t.SideId == us && state.OwnerOf(t.BaseId) == us);
        Assert.True(threatened > 0 ? header[3].Warn : header[3].Value == "none" && !header[3].Warn, $"AT RISK: {header[3].Value} ({threatened} threatened)");
        List<string> nations = state.Definition.bases.Where(b => b.income > 0 && state.OwnerOf(b.id) == us).Select(b => state.NationOf(us, b.nation)).Distinct().ToList();
        Assert.True(nations.Count >= 2 && model.Groups.Count == nations.Count && model.Columns == Math.Max(3, Math.Min(4, nations.Count)), $"a column a nation ({model.Groups.Count} of {nations.Count})");
        Assert.True(model.Groups.All(g => g.Flag != null && g.Rows.Count > 0 && g.Total == $"+{g.Rows.Sum(r => int.Parse(r.Income.TrimStart('+'), System.Globalization.NumberStyles.AllowThousands)):N0}"),
                    "each nation's flag and total");
        Assert.True(model.Groups.Select(g => int.Parse(g.Total.TrimStart('+'))).SequenceEqual(model.Groups.Select(g => int.Parse(g.Total.TrimStart('+'))).OrderByDescending(t => t)),
                    "the richest nation first");
        Assert.True(model.Groups[0].Nation == CareerRecord.NationName(nations.OrderByDescending(n => state.Definition.bases.Where(b => b.income > 0 && state.OwnerOf(b.id) == us && state.NationOf(us, b.nation) == n).Sum(b => b.income)).First()),
                    $"the nation's name: {model.Groups[0].Nation}");
        foreach (IncomeGroup group in model.Groups)
        {
            List<int> incomes = group.Rows.Select(r => int.Parse(r.Income.TrimStart('+'))).ToList();
            Assert.True(incomes.SequenceEqual(incomes.OrderByDescending(i => i)) && group.Rows.All(r => r.Flag == null && r.FlagVisibility == Visibility.Collapsed),
                        $"{group.Nation}: the richest base first, no flag on its rows");
        }
        BaseDefinition airfield = state.Definition.bases.First(b => b.kind == BaseKind.AirBase && b.income > 0 && state.OwnerOf(b.id) == us);
        BaseDefinition port = state.Definition.bases.First(b => b.kind != BaseKind.AirBase && b.income > 0 && state.OwnerOf(b.id) == us);
        Assert.True(AllRows(model).Single(r => r.Name == airfield.name).Icon == BaseGlyphs.Plane && AllRows(model).Single(r => r.Name == port.name).Icon == BaseGlyphs.Anchor,
                    "the map's glyphs: a plane for an airfield, an anchor for a port");
        int best = state.Definition.bases.Where(b => state.OwnerOf(b.id) == us).Max(b => b.income);
        IncomeRow top = AllRows(model).First(r => r.Income == $"+{best}");
        Assert.True(top.Done.Value >= 0.99 && AllRows(model).All(r => r.Done.IsStar && r.Left.IsStar && r.Tip.Contains("points a day")), "the bars against the best earner");
        List<BaseDefinition> lostAtStart = LostByHand(state);
        Assert.True(lostAtStart.Count == 0 ? model.LostAfter == "none" && model.LostNames == ""
                        : model.LostNames == string.Join(", ", lostAtStart.OrderByDescending(b => b.income).ThenBy(b => b.name, StringComparer.Ordinal).Select(b => $"{b.name} +{b.income}")),
                    $"the lost at the start ({lostAtStart.Count}): {model.LostNames} {model.LostAfter}");
        Assert.True(model.IncomeRule.Contains("00:00Z") && model.IncomeRule.Contains("lose one"), "the income rule in the (i)");
        Idle(model, "opened");

        // --- The next payment's line on a new clock minute only (the clock held otherwise) ------------------------------------------------
        DateTime minute = new DateTime(state.Now.Year, state.Now.Month, state.Now.Day, state.Now.Hour, state.Now.Minute, 0, state.Now.Kind);
        state.Now = minute.AddSeconds(10);
        Ticks(model, 1);
        string next = header[2].Value;
        int builds = model.Builds;
        state.Now = minute.AddSeconds(50);
        Ticks(model, 3);
        Assert.True(model.Builds == builds && header[2].Value == next, "within the minute: nothing rebuilt");
        state.Now = minute.AddMinutes(1).AddSeconds(5);
        Ticks(model, 1);
        Assert.True(model.Builds == builds + 1 && header[2].Value != next, $"a new minute: the line follows ({next} → {header[2].Value})");

        // --- Payments, paid by the campaign's Economy day after day ------------------------------------------------------------------------
        int paidBefore = state.IncomeHistory.Count(r => r.SideId == us);
        for (int day = 1; day <= 5; day++)
        {
            PayNextDay(sim);
            Ticks(model, 1);
            int count = Math.Min(EconomyList.ChartDays, paidBefore + day);
            IncomeRecord last = state.IncomeHistory.Last(r => r.SideId == us);
            Assert.True(model.Bars.Count == count && model.Bars.Last().Today && model.Bars.Take(count - 1).All(b => !b.Today) && model.Bars.Last().Amount == $"+{last.Amount:N0}"
                        && model.Bars.Last().Day == $"day {WarPapers.DayOfWar(state, last.Day)}" && model.NoPaymentsVisibility == Visibility.Collapsed,
                        $"day {day}: {model.Bars.Count} bars, the last {model.Bars.Last().Amount} {model.Bars.Last().Day}");
            Assert.True(model.ChartNote.StartsWith($"+{last.Amount:N0} today") && model.ChartNote.Contains("the war has cost us") == LostByHand(state).Count > 0, $"day {day}: the note {model.ChartNote}");
        }
        Assert.True(Math.Abs(model.Bars.Max(b => b.Height) - EconomyViewModel.PlotHeight) < 0.01, "the best day the plot's height");
        Idle(model, "paid");

        // --- A base of ours lost to the enemy (the clock held): the income, its row, the foot and the note follow -------------------------
        BaseDefinition lost = state.Definition.bases.First(b => b.side == us && !b.captured && !b.homeland && state.OwnerOf(b.id) == us && b.income > 0 && b.Weight == BaseWeight.Minor
                                                               && b != port && b != airfield);
        int incomeBefore = HeldIncome(state);
        sim.Invasions.Capture(lost, them, new List<GroundUnit>());
        Assert.True(state.OwnerOf(lost.id) == them, "(a base of ours lost)");
        Ticks(model, 1);
        Assert.True(header[1].Value == $"+{incomeBefore - lost.income:N0} / day" && AllRows(model).All(r => r.Name != lost.name), $"the income without it: {header[1].Value}");
        Assert.True(model.LostNames.Contains($"{lost.name} +{lost.income}") && model.LostAfter.Contains("now pay") && model.LostTip.Contains(lost.name)
                    && model.ChartNote.Contains("the war has cost us") && model.ChartNote.Contains($"(−{LostByHand(state).Sum(b => b.income)})"),
                    $"the foot: {model.LostNames}{model.LostAfter}; the note: {model.ChartNote}");
        Idle(model, "a base lost");

        // --- Two weeks and more of payments: the last fourteen, the lower days after the loss --------------------------------------------
        for (int day = 0; day < 10; day++)
            PayNextDay(sim);
        Ticks(model, 1);
        List<IncomeRecord> kept = state.IncomeHistory.Where(r => r.SideId == us).ToList();
        Assert.True(kept.Count > EconomyList.ChartDays && model.Bars.Count == EconomyList.ChartDays
                    && model.Bars.Select(b => b.Amount).SequenceEqual(kept.Skip(kept.Count - EconomyList.ChartDays).Select(r => $"+{r.Amount:N0}")),
                    $"the last two weeks: {string.Join(" ", model.Bars.Select(b => b.Amount))}");
        Assert.True(header[0].Value == $"{state.PointsOf(us):N0} pts", $"TREASURY paid: {header[0].Value}");

        // --- A base's income changed (the clock held) ----------------------------------------------------------------------------------
        int was = port.income;
        port.income = was + 7;
        Ticks(model, 1);
        Assert.True(header[1].Value == $"+{HeldIncome(state):N0} / day" && AllRows(model).Single(r => r.Name == port.name).Income == $"+{was + 7}",
                    $"the income changed: {header[1].Value}");
        port.income = was;
        Ticks(model, 1);
        Assert.True(AllRows(model).Single(r => r.Name == port.name).Income == $"+{was}", "and back");

        // --- A land front threatening a base of ours, and no longer (the clock held) ----------------------------------------------------
        state.Fronts.Threats.RemoveAll(t => t.SideId == us);
        Ticks(model, 1);
        Assert.True(header[3].Value == "none" && !header[3].Warn && header[3].Sub == "no base threatened", $"no threat: {header[3].Value}");
        var threat = new BaseThreat { BaseId = port.id, FrontId = "test", CellId = "0,0", SideId = us, Since = state.Now, Deadline = state.Now.AddHours(24), DistanceKm = 40 };
        state.Fronts.Threats.Add(threat);
        Ticks(model, 1);
        Assert.True(header[3].Value == $"−{port.income} / day" && header[3].Warn && header[3].Sub == $"{port.name} threatened" && header[3].Tip.Contains($"{port.name} +{port.income}"),
                    $"a threat: {header[3].Value} / {header[3].Sub}");
        var second = new BaseThreat { BaseId = airfield.id, FrontId = "test", CellId = "0,1", SideId = us, Since = state.Now, Deadline = state.Now.AddHours(12), DistanceKm = 30 };
        state.Fronts.Threats.Add(second);
        Ticks(model, 1);
        Assert.True(header[3].Value == $"−{port.income + airfield.income} / day" && header[3].Sub == $"{airfield.name}, {port.name} threatened", $"two, the soonest first: {header[3].Sub}");
        Idle(model, "threatened");
        state.Fronts.Threats.Remove(threat);
        state.Fronts.Threats.Remove(second);
        Ticks(model, 1);
        Assert.True(header[3].Value == "none", "the threats gone");

        // --- The switch, both ways, through its commands --------------------------------------------------------------------------------
        int rows = AllRows(model).Count;
        model.ByAmount.Command.Execute(null);
        Assert.True(model.ByAmount.On && !model.ByNation.On, "By amount chosen");
        List<IncomeRow> ranked = AllRows(model);
        List<int> amounts = ranked.Select(r => int.Parse(r.Income.TrimStart('+'))).ToList();
        Assert.True(model.Groups.Count <= 3 && model.Columns == 3 && model.Groups[0].Nation == "All nations" && model.Groups.Skip(1).All(g => g.Nation == "" && g.Total == "")
                    && ranked.Count == rows && amounts.SequenceEqual(amounts.OrderByDescending(a => a)) && ranked.All(r => r.Flag != null && r.FlagVisibility == Visibility.Visible)
                    && model.Groups[0].Total == $"+{amounts.Sum():N0}",
                    $"one list by income: {model.Groups.Count} parts, {ranked.Count} rows");
        Idle(model, "by amount");
        model.ByNation.Command.Execute(null);
        Assert.True(model.ByNation.On && !model.ByAmount.On && model.Groups.Count == nations.Count && model.Groups[0].Flag != null, "By nation again");
        Idle(model, "by nation");

        // --- Closed while the campaign runs on, reopened ---------------------------------------------------------------------------------
        Run(sim, 120);
        Ticks(model, 2);
        Assert.True(header[0].Value == $"{state.PointsOf(us):N0} pts" && header[1].Value == $"+{HeldIncome(state):N0} / day", "reopened: the header now");
        int flags = pictures.Flags;
        Idle(model, "reopened");
        Assert.True(pictures.Flags == flags, "no flag looked up on an idle tick");
        NothingLogged("the window's run");
    }

    public static void TheRealWindowRunsOnTheClassicRules()
    {
        CampaignSim sim = NewSim(newRules: false);
        CampaignState state = sim.State;
        Run(sim, 60);
        var model = new EconomyViewModel(sim, new Pictures());
        Ticks(model, 2);
        Assert.True(state.Fronts?.Started != true && model.Header[3].Key == "" && model.Header[2].Key == "NEXT PAYMENT", "no land war: no AT RISK box");
        Assert.True(model.Bars.Count == state.IncomeHistory.Count(r => r.SideId == state.PlayerSideId)
                    && (model.Bars.Count > 0 || model.NoPayments.StartsWith("No payment yet") && model.NoPaymentsVisibility == Visibility.Visible), $"the payments: {model.Bars.Count}");
        model.ByAmount.Command.Execute(null);
        model.ByNation.Command.Execute(null);
        Idle(model, "classic");
        PayNextDay(sim);
        Ticks(model, 1);
        Assert.True(model.Bars.Count >= 1 && model.Bars.Last().Today && model.NoPaymentsVisibility == Visibility.Collapsed, "a payment on the classic rules");
        Idle(model, "classic paid");
        NothingLogged("the classic window's run");
    }

    // ((Rework Q1.6, as Q1.4's: the window's real bounds, the theme's scroll) The window parsed by the game's own Noesis as the
    // game parses it (its includes put in), bound to the real view model over a live campaign (two weeks of payments, a base lost, a base
    // threatened), and laid out both ways at the narrowest window and the widest (Layout.WindowSizes: 1100 x 560, 1824 x 900), every scroll
    // the theme's (Layout.Settle): no parse error, no exception, the shared checks (Layout.Check: every text whole or trimmed, nothing clipped
    // either way, the switch whole), one scroll (BodyScroll) inside the window, a bar a day across the chart's width, the columns side by side.
    public static void TheWindowParsesAndLaysOutAtEveryWidth()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("EconomyWindow.xaml"), Read);
        CampaignSim sim = NewSim(newRules: true);
        CampaignState state = sim.State;
        string us = state.PlayerSideId;
        Run(sim, 30);
        for (int day = 0; day < 15; day++)
            PayNextDay(sim);
        BaseDefinition lost = state.Definition.bases.First(b => b.side == us && !b.captured && !b.homeland && state.OwnerOf(b.id) == us && b.income > 0 && b.Weight == BaseWeight.Minor);
        sim.Invasions.Capture(lost, Enemy(state), new List<GroundUnit>());
        BaseDefinition held = state.Definition.bases.First(b => state.OwnerOf(b.id) == us && b.income > 0);
        state.Fronts.Threats.Add(new BaseThreat { BaseId = held.id, FrontId = "test", CellId = "0,0", SideId = us, Since = state.Now, Deadline = state.Now.AddHours(24) });
        var model = new EconomyViewModel(sim, new Pictures());
        foreach (var (width, height) in Layout.WindowSizes)
        {
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            Assert.True(root != null, "parsed");
            root.DataContext = new WindowStandIn { ViewWidth = width, ViewHeight = height, Body = model, Header = model.Header };
            View view = GUI.CreateView(root);
            view.SetSize((int)width, (int)height);
            double time = 0;
            foreach (SwitchChoice choice in model.Switch)
            {
                choice.Command.Execute(null);
                Ticks(model, 2);
                Layout.Settle(view, root, ref time);
                string at = $"{choice.Name} at {width} x {height}";
                Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{at}: the window {root.ActualWidth} x {root.ActualHeight}");
                Layout.Check(root, at);
                var texts = Descendants(root).OfType<TextBlock>().Where(t => Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
                Assert.True(texts.Count > 40, $"{at}: texts measured ({texts.Count})");
                List<ScrollViewer> scrolls = Descendants(root).OfType<ScrollViewer>().Where(Shown).ToList();
                Assert.True(scrolls.Count == 1 && scrolls[0].Name == "BodyScroll" && !Descendants(scrolls[0]).OfType<ScrollViewer>().Any(Shown), $"{at}: one scroll ({scrolls.Count})");
                Point corner = scrolls[0].TranslatePoint(new Point(0, 0), root);
                Assert.True(corner.X >= 0 && corner.X + scrolls[0].ActualWidth <= width + 1 && scrolls[0].ActualWidth > width - 60 && scrolls[0].ActualHeight > 150,
                            $"{at}: the scroll at {corner.X:0}, {scrolls[0].ActualWidth:0} x {scrolls[0].ActualHeight:0}");
                // A bar a day, together across the chart's width (the window's); the columns side by side, each inside the window.
                List<Border> bars = Descendants(root).OfType<Border>().Where(b => Shown(b) && b.Name == "Bar").ToList();
                Assert.True(bars.Count == EconomyList.ChartDays && bars.All(b => b.ActualWidth > 30), $"{at}: the bars {bars.Count}, {bars.FirstOrDefault()?.ActualWidth:0} wide");
                double chart = bars.Last().TranslatePoint(new Point(bars.Last().ActualWidth, 0), root).X - bars[0].TranslatePoint(new Point(0, 0), root).X;
                Assert.True(chart > width - 120, $"{at}: the chart {chart:0} wide ({string.Join(" ", bars.Select(b => $"{b.TranslatePoint(new Point(0, 0), root).X:0}/{b.ActualWidth:0}"))}; the scroll {scrolls[0].ActualWidth:0})");
                List<TextBlock> names = texts.Where(t => model.Groups.SelectMany(g => g.Rows).Any(r => r.Name == t.Text)).ToList();
                double right = names.Max(t => t.TranslatePoint(new Point(t.ActualWidth, 0), root).X);
                Assert.True(names.Count == model.Groups.Sum(g => g.Rows.Count) && right < width && names.All(t => t.ActualWidth > 40),
                            $"{at}: the base names ({names.Count}) inside the window");
                int columns = names.Select(t => Math.Round(t.TranslatePoint(new Point(0, 0), root).X)).Distinct().Count();
                Assert.True(columns == Math.Min(model.Columns, model.Groups.Count), $"{at}: {columns} columns side by side");
                Assert.True(Descendants(root).OfType<Image>().Any(Shown), $"{at}: the flags");
            }
        }
        NothingLogged("the window laid out");
    }

    private static bool Shown(UIElement element)
    {
        for (DependencyObject at = element; at != null; at = VisualTreeHelper.GetParent(at))
            if (at is UIElement e && e.Visibility != Visibility.Visible)
                return false;
        return true;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject at)
    {
        int n = VisualTreeHelper.GetChildrenCount(at);
        for (int i = 0; i < n; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(at, i);
            yield return child;
            foreach (DependencyObject deeper in Descendants(child))
                yield return deeper;
        }
    }

    // Every {Binding a.b} of the Economy window's XAML is a public property of the model it binds to, each element read against its own data
    // context: the window's model at the root, the Economy view model under DataContext="{Binding Body}", each item template against its items'
    // type (the item panels' too); the shared header against the Economy view model.
    public static void EveryBindingOfTheEconomyWindowExists()
    {
        string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
        string ui = Path.Combine(repo, "src", "UI");
        XElement view = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Strategy", "Panels", "EconomyWindow.xaml"))).Root;
        XElement styles = XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripStyles.xaml"))).Root;
        string window = File.ReadAllText(Path.Combine(ui, "Strategy", "StripWindowViewModel.cs"));
        string Key(XElement e) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key")?.Value;
        var templates = view.Descendants().Concat(styles.Descendants()).Where(e => e.Name.LocalName == "DataTemplate" && Key(e) != null).ToDictionary(Key);
        var missing = new List<string>();
        var checkedTemplates = new HashSet<string>();
        var seen = new HashSet<string>();
        Type Window = typeof(UiTestRunner);

        Type Resolve(Type at, string path, string where)
        {
            if (at == Window)
            {
                if (path == "Body")
                    return typeof(EconomyViewModel);
                if (!Regex.IsMatch(window, $@"public [\w<>.]+ {path}\b"))
                    missing.Add($"{where}: {path} (StripWindowViewModel)");
                return null;
            }
            Type type = at;
            foreach (string part in path.Split('.'))
            {
                type = type?.GetProperty(part, BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
                if (type == null)
                {
                    missing.Add($"{where}: {path} ({at.Name})");
                    return null;
                }
            }
            seen.Add($"{at.Name}.{path}");
            return type;
        }
        Type ItemOf(Type list) => list?.IsGenericType == true ? list.GetGenericArguments()[0] : null;
        string PathOf(string value) => Regex.Match(value ?? "", @"^\{Binding(?: Path=)?\s*([\w.]*)").Groups[1].Value;
        bool Bound(string value) => value != null && value.StartsWith("{Binding") && !value.Contains("ElementName=");
        string StaticKey(string value) => Regex.Match(value ?? "", @"^\{StaticResource ([\w.]+)\}").Groups[1].Value;

        void Template(XElement template, Type type, string where)
        {
            if (template == null || type == null)
                return;
            checkedTemplates.Add(Key(template) ?? where);
            foreach (XElement child in template.Elements())
                Walk(child, type, where);
        }

        void Walk(XElement e, Type at, string where)
        {
            string local = e.Name.LocalName;
            if (local.EndsWith(".Resources"))
                return;
            if (local == "DataTemplate")
            {
                Template(e, at, where);
                return;
            }
            Type context = at;
            XAttribute dataContext = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "DataContext");
            if (Bound(dataContext?.Value))
                context = Resolve(at, PathOf(dataContext.Value), where) ?? at;
            foreach (XAttribute attribute in e.Attributes())
            {
                if (attribute == dataContext || !Bound(attribute.Value))
                    continue;
                string path = PathOf(attribute.Value);
                if (path.Length == 0)
                    continue;
                Type type = Resolve(context, path, $"{where}/{local}.{attribute.Name.LocalName}");
                if (attribute.Name.LocalName == "ItemsSource")
                {
                    string key = StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ItemTemplate")?.Value);
                    XElement inline = e.Elements().FirstOrDefault(c => c.Name.LocalName == "ItemsControl.ItemTemplate")?.Elements().FirstOrDefault();
                    Template(key.Length > 0 ? templates.GetValueOrDefault(key) : inline, ItemOf(type), $"{where}/{path}[]");
                }
                if (attribute.Name.LocalName == "Content" && local == "ContentControl")
                    Template(templates.GetValueOrDefault(StaticKey(e.Attributes().FirstOrDefault(a => a.Name.LocalName == "ContentTemplate")?.Value)), type, $"{where}/{path}");
            }
            foreach (XElement child in e.Elements())
                if (child.Name.LocalName != "ItemsControl.ItemTemplate")
                    Walk(child, context, where);
        }

        Walk(view, Window, "EconomyWindow");
        Walk(XDocument.Parse(File.ReadAllText(Path.Combine(ui, "Kit", "StripHeader.xaml"))).Root, typeof(EconomyViewModel), "StripHeader");
        Assert.True(missing.Count == 0, $"bindings with no public property: {string.Join("; ", missing.Distinct())}");
        foreach (string key in new[] { "SegmentItem", "KpiBox" })
            Assert.True(checkedTemplates.Contains(key), $"(the {key} template read against its type)");
        foreach (string bound in new[] { "EconomyViewModel.Columns", "PaymentBar.Today", "IncomeRow.Done", "EconomyViewModel.LostNames", "IncomeGroup.Rows", "SwitchChoice.Name" })
            Assert.True(seen.Contains(bound), $"(read against its type: {bound})");
        Assert.True(checkedTemplates.Count >= 5, $"(the item templates read: {checkedTemplates.Count})");
    }
}
