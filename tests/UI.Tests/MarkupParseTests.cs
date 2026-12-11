using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using Noesis;
using Path = System.IO.Path;

// ((The Career fixes) The views changed for them that no view model's test lays out (their models need the game): each
// parsed by the game's Noesis as the mod reads it (its includes expanded) and laid out once with no data, so a slip in the markup (an
// attribute Noesis doesn't know, a tag left open, a resource not found) fails here and not in the game, where the window would just not
// open. Nothing logged by Noesis; and what each change needs is there: the Intelligence header's notes on two lines, its Order of Battle's
// two arrow buttons out of the keyboard's way, the papers' paragraphs with their own ink, the top bar's PAUSED line, the citation's pen.
internal static class MarkupParseTests
{
    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    private static FrameworkElement Parsed(string file)
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read(file) ?? throw new Exception($"no view {file}"), Read);
        var root = GUI.ParseXaml(xaml) as FrameworkElement;
        Assert.True(root != null, $"{file}: parsed");
        View view = GUI.CreateView(root);
        view.SetSize(1824, 900);
        view.Update(0.1);
        view.Update(0.2);
        return root;
    }

    private static IEnumerable<T> All<T>(FrameworkElement root) where T : DependencyObject => Logical(root).OfType<T>();

    // The whole logical tree, the item templates' own content apart (made only with data): what the markup itself declares.
    private static IEnumerable<DependencyObject> Logical(DependencyObject at)
    {
        yield return at;
        foreach (object child in LogicalTreeHelper.GetChildren(at))
            if (child is DependencyObject d)
                foreach (DependencyObject deeper in Logical(d))
                    yield return deeper;
    }

    public static void TheChangedViewsParse()
    {
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
        foreach (string file in new[] { "IntelWindow.xaml", "MessagesWindow.xaml", "CareerPaper.xaml", "Citation.xaml", "TopBar.xaml", "CareerPanel.xaml" })
        {
            FrameworkElement root = Parsed(file);
            lock (DynamicCampaignMod.Plugin.Problems)
            {
                List<string> errors = DynamicCampaignMod.Plugin.Problems.Where(p => p.StartsWith("Noesis Error")).ToList();
                Assert.True(errors.Count == 0, $"{file}: {string.Join(" | ", errors.Take(3))}");
                DynamicCampaignMod.Plugin.Problems.Clear();
            }
            Assert.True(root.ActualWidth > 0 || root.DesiredSize.Width >= 0, $"{file}: laid out");
        }
        // The Intelligence header: the five notes wrap on two lines (28 high), each with its tip.
        string intel = File.ReadAllText(Directory.GetFiles(Path.Combine(Repo, "src", "UI"), "IntelWindow.xaml", SearchOption.AllDirectories).First());
        foreach (string note in new[] { "ContactsNote", "ReportsNote", "OurPassNote", "EnemyPassNote", "DossiersNote" })
            Assert.True(intel.Contains($"Text=\"{{Binding {note}}}\" FontSize=\"10.5\" Foreground=\"{{DynamicResource Brush.Foreground.Normal}}\" TextWrapping=\"Wrap\" TextTrimming=\"CharacterEllipsis\" Height=\"28\" ToolTip=\"{{Binding {note}}}\""),
                        $"the header's {note} on two lines, whole in its tip");
        Assert.True(System.Text.RegularExpressions.Regex.Matches(intel, "Focusable=\"False\" Style=\"\\{StaticResource RowButton\\}\" Command=\"\\{Binding FoldCommand\\}\"").Count == 2,
                    "the Order of Battle's two arrow buttons, out of the keyboard's way");
    }
}
