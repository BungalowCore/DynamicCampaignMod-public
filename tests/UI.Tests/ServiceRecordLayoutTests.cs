using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Input;
using DynamicCampaignMod.UI.Honours;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using Path = System.IO.Path;

// ((A larger service record) The Service Record's view (Honours/
// CareerPanel.xaml) parsed and laid out by the game's Noesis at the strip windows' two bounds, over a stand-in for its view model (the real
// one needs the game: its pictures, its options): a Captain's first day, then a long career (long names, a dozen
// ribbons, forty lines of record, promotions and a relief, a post waiting). Every text whole or wrapped, nothing clipped or squeezed, both
// columns inside the window at the large size and scrolling as a whole at the small one, the log scrolling inside its box, the ribbons'
// names under them, "Open the citation" whole, no CONTINUE; nothing logged by Noesis (a binding with no member, a XAML error).
internal static class ServiceRecordLayoutTests
{
    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static string View() => File.ReadAllText(Path.Combine(Repo, "src", "UI", "Honours", "CareerPanel.xaml"));

    private static ServiceRecordStandIn FirstDay() => new ServiceRecordStandIn
    {
        Name = "Gary Holloway", CharacterLine = "Submariner · Aggressive",
        Reputation = "\"Capt. Holloway: a submariner known for pushing the ships hard and closing with the enemy.\"",
        CommandLine = "SUBRON 20 (a task force) · 1 ship · Northern South China Sea sector", RankName = "Captain",
        PointsValue = "72", PointsNeed = " / 90", ProgressWidth = 344, NextRank = "Commodore", Today = "+72 today",
        WaitLine = "Not before 4 Jun: 3 days as Captain",
        NextLine = "Next: Commodore at 90 promotion points and not before 4 Jun (3 days as Captain), a task group (2-3 task forces); HQ then offers you up to 3 posts.",
        RackNote = "3 awards · click a ribbon for its citation",
        // (Their dates written unlike the log's, so a caption's text is found as a caption.)
        Ribbons = new[] { ("navy_cross", "Navy Cross", "1 Jun 85 · his"), ("combat_action", "Combat Action Ribbon", "1 Jun 85 · his"), ("unit_presidential", "Presidential Unit Citation", "1 Jun 85 · to SUBRON 20") }
            .Select(r => new RibbonModel(null, r.Item1, (ImageSource)null, 166, 46) { Name = r.Item2, Line = r.Item3 }).ToList(),
        Posts = new List<RecordLine> { Line("SUBRON 20 (a task force)", "Captain · since 1 June 1985") },
        Log = new List<LogRow>
        {
            Row("1 Jun 85", "Order carried out: Raid the lanes into Tsoying", "+10"), Row("1 Jun 85", "Combat Action Ribbon", "+2"),
            Row("1 Jun 85", "Presidential Unit Citation (to SUBRON 20)", "+10"), Row("1 Jun 85", "Navy Cross", "+40"), Row("1 Jun 85", "Took command of SUBRON 20", ""),
        },
        LatestName = "Combat Action Ribbon", LatestDate = "1 June 1985 · +2 promotion points",
        LatestDeed = "For active participation in combat as commander of SUBRON 20, 1 June 1985: his command's first action in the battle 10 nm from Tsoying.",
        LatestSigned = "Signed: RADM Eugene Dorsey, Commander Northern South China Sea sector",
    };

    private static ServiceRecordStandIn LongCareer()
    {
        ServiceRecordStandIn model = FirstDay();
        model.Name = "Konstantin Aleksandrovich Rozhdestvensky";
        model.CharacterLine = "Naval aviator · Meticulous planner · Glory-seeker";
        model.CommandLine = "Indian Ocean and Western Australia sector · 14 ships · 3 task forces · 2 bases";
        model.RankName = "Kapitan 1-go ranga";
        model.PointsValue = "1,184";
        model.PointsNeed = " / 1,300";
        model.WaitLine = null;
        model.NextLine = "Promoted Kontr-admiral: a post waits for your choice.";
        model.Ribbons = Enumerable.Range(0, 12).Select(i => new RibbonModel(null, i % 2 == 0 ? "bronze_star" : "commendation", (ImageSource)null, 166, 46, count: 1 + i % 3)
        {
            Name = i % 3 == 0 ? "Order of the Red Banner of Labour, 2nd class" : "Navy Commendation Medal", Line = $"{i + 1} Jun 85 · to Pacific Fleet Landing Group",
        }).ToList();
        model.Posts = Enumerable.Range(0, 6).Select(i => Line($"Japanese Pacific Approaches sector, post {i + 1}", $"Vice Admiral · {i + 1} June 1985 to {i + 4} June 1985")).ToList();
        model.Log = Enumerable.Range(0, 40).Select(i => Row($"{1 + i % 28} Jun 85",
            i % 4 == 0 ? "Order failed: Hold the waters 120 nm from Petropavlovsk-Kamchatsky against the enemy's main force for three days" : "Meritorious Unit Commendation (to DESRON 15)",
            i % 4 == 0 ? "-10" : "+3")).ToList();
        model.Events = Enumerable.Range(0, 9).Select(i => Line($"{3 + i} June 1985", i == 4 ? "Relieved: your flagship Kirov was sunk; reassigned to a task force" : "Promoted Rear Admiral: Sea of Japan sector")).ToList();
        model.LatestDeed = "For extraordinary heroism as commander of the Indian Ocean and Western Australia sector, 28 June 1985: victory against a force 2.4 times as strong "
                           + "in the battle 212 nm from Diego Garcia, two carriers and a battleship sunk for the loss of a single destroyer.";
        return model;
    }

    private static RecordLine Line(string label, string value) => new RecordLine(label, value);

    private static LogRow Row(string date, string text, string mark) => new LogRow(date, text, mark, "its deed", mark.StartsWith("+") ? new Relay() : null);

    private sealed class Relay : ICommand
    {
        public event System.EventHandler CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object parameter) => true;
        public void Execute(object parameter) { }
    }

    public static void TheServiceRecordLaysOutAtItsSizes()
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
        string xaml = View();
        foreach (var (name, make) in new (string, Func<ServiceRecordStandIn>)[] { ("a first day", FirstDay), ("a long career", LongCareer) })
            foreach (var (width, height) in Layout.WindowSizes)
            {
                ServiceRecordStandIn model = make();
                model.ViewWidth = width;
                model.ViewHeight = height;
                model.ProgressWidth = model.Sizes.RankWidth * 0.8;
                foreach (RibbonModel ribbon in model.Ribbons.ToList())
                    model.Ribbons[model.Ribbons.IndexOf(ribbon)] = new RibbonModel(null, "bronze_star", (ImageSource)null, model.Sizes.RibbonWidthFor(model.Ribbons.Count),
                        model.Sizes.RibbonHeightFor(model.Ribbons.Count), count: ribbon.Count.Length > 0 ? 2 : 1)
                    {
                        Name = ribbon.Name, Line = ribbon.Line, CaptionVisibility = model.Sizes.Captions(model.Ribbons.Count) ? Visibility.Visible : Visibility.Collapsed,
                    };
                var root = (FrameworkElement)GUI.ParseXaml(xaml);
                root.DataContext = model;
                View view = GUI.CreateView(root);
                view.SetSize((int)width, (int)height);
                double time = 0;
                Layout.Settle(view, root, ref time);
                string where = $"{name} at {width} x {height}";
                Assert.True(Math.Abs(root.ActualWidth - width) < 1 && Math.Abs(root.ActualHeight - height) < 1, $"{where}: the window {root.ActualWidth} x {root.ActualHeight}");
                Layout.Check(root, where);
                List<TextBlock> texts = Layout.Descendants(root).OfType<TextBlock>().Where(Layout.Shown).ToList();
                // (No text runs out of the window's width.)
                foreach (TextBlock text in texts.Where(t => !string.IsNullOrEmpty(t.Text)))
                {
                    Point corner = text.TranslatePoint(new Point(0, 0), root);
                    Assert.True(corner.X >= -0.5 && corner.X + text.ActualWidth <= width + 0.5, $"{where}: \"{text.Text}\" from {corner.X:0} to {corner.X + text.ActualWidth:0}");
                }
                // (And none out of its own box: every text and button inside the panel it sits in (the boxes with a padding), so a
                // citation beside its medal keeps a column of its own at the least width.)
                foreach (FrameworkElement inside in texts.Where(t => !string.IsNullOrEmpty(t.Text)).Cast<FrameworkElement>().Concat(Layout.Descendants(root).OfType<Button>().Where(Layout.Shown)))
                {
                    DependencyObject up = VisualTreeHelper.GetParent(inside);
                    while (up != null && !(up is Border b && b.Padding.Left >= 12 && b.BorderThickness.Left > 0))
                        up = VisualTreeHelper.GetParent(up);
                    if (!(up is Border box))
                        continue;
                    Point at = inside.TranslatePoint(new Point(0, 0), box);
                    Assert.True(at.X >= -0.5 && at.X + inside.ActualWidth <= box.ActualWidth + 0.5,
                                $"{where}: \"{(inside as TextBlock)?.Text ?? (inside as Button)?.Content}\" from {at.X:0} to {at.X + inside.ActualWidth:0} in a box {box.ActualWidth:0} wide");
                }
                TextBlock deed = texts.First(t => t.Text == model.LatestDeed);
                Assert.True(deed.ActualWidth >= 200, $"{where}: the citation's text {deed.ActualWidth:0} wide beside its medal");
                // (The blocks the first Career test found cut: the posts held, the log, the citation, each shown.)
                foreach (string head in new[] { "Posts held", "Service record", "Latest citation", "Ribbons", "Campaign record" })
                    Assert.True(texts.Any(t => t.Text == head), $"{where}: {head}");
                Assert.True(texts.Any(t => t.Text == model.LatestSigned) && texts.Any(t => t.Text == model.LatestDeed), $"{where}: the citation's deed and who signed it");
                // (A ribbon's name and date under it while the rack fits one row; a dozen ribbons: the small ones alone, a few rows at most.)
                bool captions = model.Sizes.Captions(model.Ribbons.Count);
                Assert.True(captions == texts.Any(t => t.Text == model.Ribbons[0].Line) && (model.Ribbons.Count > 3 || captions || width < 1200),
                            $"{where}: a ribbon's name and date under it ({(captions ? "captions" : "small ribbons")}, {model.Sizes.RibbonsARow} a row)");
                Assert.True(model.WaitLine == null || texts.Any(t => t.Text == model.WaitLine), $"{where}: when the next rank can come");
                List<Button> buttons = Layout.Descendants(root).OfType<Button>().Where(Layout.Shown).ToList();
                Assert.True(buttons.Any(b => (b.Content as string) == "Open the citation") && !buttons.Any(b => (b.Content as string) == "Continue"), $"{where}: Open the citation, no CONTINUE");
                // (The columns: at the large size as high as the window and not scrolling; at the small one scrolling as a whole. The log's own
                // scroll inside its box, of a fair height, scrolling a long career.)
                List<ScrollViewer> scrolls = Layout.Descendants(root).OfType<ScrollViewer>().Where(Layout.Shown).ToList();
                ScrollViewer left = scrolls[0], right = scrolls.First(s => s != left && !Layout.Descendants(left).Contains(s));
                bool large = height >= 880;
                // (A long career's six posts held scroll the left column, as they should; a first day's one does not.)
                Assert.True(large ? right.ScrollableHeight < 1 && (model.Posts.Count > 3 || left.ScrollableHeight < 1) : right.ScrollableHeight > 50,
                            $"{where}: the columns' scroll ({left.ScrollableHeight:0}, {right.ScrollableHeight:0})");
                ScrollViewer log = Layout.Descendants(right).OfType<ScrollViewer>().Where(Layout.Shown).First();
                Assert.True(log.ActualHeight > 150 && (model.Log.Count < 20 || log.ScrollableHeight > 100), $"{where}: the log {log.ActualHeight:0} high, scrolling {log.ScrollableHeight:0}");
                // (Eight lines before it scrolls, by a line's real height: nine would need a tighter line than reads well.)
                double line = Layout.Descendants(log).OfType<Button>().First().ActualHeight;
                if (large && model.Log.Count < 20)
                    Assert.True(line > 20 && log.ActualHeight >= 8 * line, $"{where}: room for eight lines of record ({log.ActualHeight:0} of lines {line:0} high)");
            }
        lock (DynamicCampaignMod.Plugin.Problems)
            Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, $"logged: {string.Join(" | ", DynamicCampaignMod.Plugin.Problems.Take(4))}");
    }
}

// The Service Record's view model's members as CareerPanel.xaml binds them (Core.Tests' XamlTests check the names against the real model).
// Public, as Noesis binds only to public types.
public sealed class ServiceRecordStandIn : Observable
{
    public double ViewWidth { get; set; }
    public double ViewHeight { get; set; }
    public RecordSizes Sizes => new RecordSizes(ViewWidth, ViewHeight);
    public ImageSource NationFlag => null;
    public ImageSource NavyEmblem => null;
    public Visibility EmblemVisibility => Visibility.Collapsed;
    public string NationName => "United States";
    public string NavyName => "US Navy";
    public List<RecordLine> Figures { get; } = new[] { "Days in command", "Battles fought", "Battles won", "Battles lost", "Enemy ships sunk", "Aircraft shot down", "Ships lost", "Aircraft lost", "Awards" }
        .Select((label, i) => new RecordLine(label, $"{i * 7}")).ToList();
    public List<RecordLine> Posts { get; set; } = new List<RecordLine>();
    public Visibility NoPostsVisibility => Posts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public PortraitStandIn Portrait { get; } = new PortraitStandIn();
    public string Name { get; set; }
    public string CharacterLine { get; set; }
    public string CharacterTip => "role-play only";
    public string Reputation { get; set; }
    public string CommandLabel => "Command";
    public string CommandLine { get; set; }
    public string RankName { get; set; }
    public string RankTip => "Your rank";
    public ImageSource RankInsignia => null;
    public Visibility InsigniaVisibility => Visibility.Collapsed;
    public Visibility BoardVisibility => Visibility.Visible;
    public Geometry BoardMarks { get; } = Geometry.Parse("M 14,4 L 44,4 L 44,7 L 14,7 Z");
    public string PointsLabel => "Promotion points";
    public string PointsValue { get; set; }
    public string PointsNeed { get; set; }
    public Visibility ProgressVisibility => Visibility.Visible;
    public double ProgressWidth { get; set; }
    public string NextRank { get; set; }
    public ImageSource NextInsignia => null;
    public Visibility NextInsigniaVisibility => Visibility.Collapsed;
    public Visibility NextVisibility => Visibility.Visible;
    public string Today { get; set; }
    public string NextLine { get; set; }
    public string ProgressNote => "Awards bring promotion points.";
    public string WaitLine { get; set; }
    public Visibility WaitVisibility => string.IsNullOrEmpty(WaitLine) ? Visibility.Collapsed : Visibility.Visible;
    public List<RibbonModel> Ribbons { get; set; } = new List<RibbonModel>();
    public Visibility NoRibbonsVisibility => Ribbons.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string RackNote { get; set; }
    public List<LogRow> Log { get; set; } = new List<LogRow>();
    public Visibility NoLogVisibility => Log.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string LatestName { get; set; }
    public string LatestDate { get; set; }
    public string LatestDeed { get; set; }
    public string LatestSigned { get; set; }
    // (No picture here, but its place taken as in the game: the medal's box is as wide with or without it.)
    public ImageSource LatestMedal => null;
    public Visibility LatestMedalVisibility => Visibility.Visible;
    public Visibility LatestVisibility => LatestName != null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NoLatestVisibility => LatestName == null ? Visibility.Visible : Visibility.Collapsed;
    public List<RecordLine> Events { get; set; } = new List<RecordLine>();
    public Visibility EventsVisibility => Events.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public ICommand ReadLatestCommand => null;
}

public sealed class PortraitStandIn
{
    public string Tip => "Capt. Gary Holloway";
    public ImageSource Picture => null;
    public Visibility PictureVisibility => Visibility.Collapsed;
    public Visibility NoPhotoVisibility => Visibility.Visible;
}
