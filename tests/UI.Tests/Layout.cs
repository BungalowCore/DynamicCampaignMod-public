using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Noesis;
using Path = System.IO.Path;

// ((Rework Q1.6) What the windows' layout tests share:
// - the windows' real bounds, the narrowest and the widest (IntelWindowViewModel's LeastWidth x LeastHeight and MostWidth x MostHeight, read
//   from its source: the strip windows take INTEL's size, StripWindowViewModel), and the Fleet's docked column (600 wide, the top bar to the
//   bottom bar at 1080p, at 100 % and 150 % UI scale);
// - the theme's ScrollViewer: the tests' Noesis has no theme, and its fallback ScrollViewer is a Border round a ContentPresenter that gives
//   the content its own width, centred, so nothing inside a scroll had the window's width. WPF's own template (Aero's, without its corner:
//   the content presenter beside a vertical bar 12 wide) is put on every ScrollViewer once the view has made them (Settle);
// - the checks: every text whole or trimmed, nothing clipped by its place either way (a layout clip narrower or shorter than the element),
//   no text taller than its place, every button and switch whole, no row of things side by side wider than its place.
internal static class Layout
{
    public static (double Width, double Height)[] WindowSizes
    {
        get
        {
            string repo = typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;
            string intel = File.ReadAllText(Path.Combine(repo, "src", "UI", "Intel", "IntelWindowViewModel.cs"));
            double Of(string name) => double.Parse(Regex.Match(intel, $@"\b{name} = (\d+)").Groups[1].Value);
            var sizes = new[] { (Of("LeastWidth"), Of("LeastHeight")), (Of("MostWidth"), Of("MostHeight")) };
            Assert.True(sizes[0] == (1100, 560) && sizes[1] == (1824, 900), $"(the window's bounds: {sizes[0]}, {sizes[1]})");
            // (The real least height at 150 %: 720 less the top bar, the 52 px bar and the window's frame.)
            sizes[0].Item2 = LeastRealHeight;
            return sizes;
        }
    }

    public const double LeastRealHeight = 538;

    // The Fleet's column: 600 wide, 1080 less the top bar (58) and the bottom bar (52); at 150 % UI scale 1080 / 1.5 less the same.
    public static readonly (double Width, double Height)[] FleetSizes = { (600, 1080 - 58 - 52), (600, 1080 / 1.5 - 58 - 52) };

    private static ControlTemplate _themeScroll;

    public static ControlTemplate ThemeScroll => _themeScroll ??= (ControlTemplate)((ResourceDictionary)GUI.ParseXaml(
        "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
        + "<ControlTemplate x:Key=\"Scroll\" TargetType=\"{x:Type ScrollViewer}\"><Grid><Grid.ColumnDefinitions><ColumnDefinition Width=\"*\"/><ColumnDefinition Width=\"Auto\"/></Grid.ColumnDefinitions>"
        + "<ScrollContentPresenter Margin=\"{TemplateBinding Padding}\" CanContentScroll=\"{TemplateBinding CanContentScroll}\"/>"
        + "<ScrollBar x:Name=\"PART_VerticalScrollBar\" Grid.Column=\"1\" Width=\"12\" Value=\"{TemplateBinding VerticalOffset}\" Maximum=\"{TemplateBinding ScrollableHeight}\""
        + " ViewportSize=\"{TemplateBinding ViewportHeight}\" Visibility=\"{TemplateBinding ComputedVerticalScrollBarVisibility}\"/></Grid></ControlTemplate></ResourceDictionary>"))["Scroll"];

    // The view updated, the theme's template put on every ScrollViewer it made (a tab or a switch makes new ones), updated again until none
    // is left without it.
    public static void Settle(View view, FrameworkElement root, ref double time)
    {
        view.Update(time += 0.1);
        for (int round = 0; round < 4; round++)
        {
            List<ScrollViewer> bare = Descendants(root).OfType<ScrollViewer>().Where(s => s.Template != ThemeScroll).ToList();
            if (bare.Count == 0)
                break;
            foreach (ScrollViewer scroll in bare)
                scroll.Template = ThemeScroll;
            view.Update(time += 0.1);
        }
        view.Update(time += 0.1);
        Assert.True(Descendants(root).OfType<ScrollViewer>().All(s => s.Template == ThemeScroll), "(every scroll the theme's)");
    }

    // The checks every window's layout test makes (`at` names the case in a failure).
    public static void Check(FrameworkElement root, string at)
    {
        var texts = Descendants(root).OfType<TextBlock>().Where(t => Shown(t) && !string.IsNullOrEmpty(t.Text)).ToList();
        Assert.True(texts.Count > 5, $"{at}: texts measured ({texts.Count})");
        List<string> cut = texts.Where(t => t.TextTrimming == TextTrimming.None && t.TextWrapping == TextWrapping.NoWrap && t.DesiredSize.Width - t.Margin.Left - t.Margin.Right > t.ActualWidth + 0.5)
            .Select(t => $"\"{t.Text}\" {t.DesiredSize.Width:0}>{t.ActualWidth:0}").ToList();
        Assert.True(cut.Count == 0, $"{at}: cut texts: {string.Join("; ", cut.Take(6))}");
        List<string> clipped = Clipped(root);
        Assert.True(clipped.Count == 0, $"{at}: clipped: {string.Join("; ", clipped.Take(6))}");
        List<string> spilling = texts.Where(t => t.TextTrimming == TextTrimming.None && t.DesiredSize.Height - t.Margin.Top - t.Margin.Bottom > t.ActualHeight + 0.5)
            .Select(t => $"\"{t.Text}\" {t.DesiredSize.Height:0}>{t.ActualHeight:0}").ToList();
        Assert.True(spilling.Count == 0, $"{at}: texts taller than their place: {string.Join("; ", spilling.Take(6))}");
        List<string> squeezed = Descendants(root).OfType<FrameworkElement>().Where(e => (e is Button || e is ItemsControl && !(e is ListBox)) && Shown(e)
                                                                                      && e.DesiredSize.Width - e.Margin.Left - e.Margin.Right > e.ActualWidth + 0.5)
            .Select(e => $"{e.GetType().Name} {(e as ContentControl)?.Content} {e.DesiredSize.Width:0}>{e.ActualWidth:0}").ToList();
        foreach (StackPanel row in Descendants(root).OfType<StackPanel>().Where(p => p.Orientation == Orientation.Horizontal && Shown(p)))
        {
            double sum = 0;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(row); i++)
                if (VisualTreeHelper.GetChild(row, i) is FrameworkElement child && child.Visibility != Visibility.Collapsed)
                    sum += child.ActualWidth + child.Margin.Left + child.Margin.Right;
            double place = row.ActualWidth;
            for (DependencyObject up = VisualTreeHelper.GetParent(row); up is FrameworkElement holder && !(holder is Grid); up = VisualTreeHelper.GetParent(up))
                place = Math.Min(place, holder.ActualWidth);
            if (sum > place + 0.5)
                squeezed.Add($"a row {sum:0}>{place:0} ({string.Join(" ", Descendants(row).OfType<TextBlock>().Select(t => t.Text).Take(4))})");
        }
        Assert.True(squeezed.Count == 0, $"{at}: squeezed: {string.Join("; ", squeezed.Take(6))}");
    }

    // A text, a glyph, a picture or a dot cut by its place: a layout clip narrower or shorter than it.
    public static List<string> Clipped(FrameworkElement root) =>
        Descendants(root).OfType<FrameworkElement>().Where(e => (e is TextBlock t && !string.IsNullOrEmpty(t.Text) || e is Noesis.Path || e is Image || e is Ellipse) && Shown(e))
            .Select(e => (Element: e, Clip: VisualTreeHelper.GetClip(e)))
            .Where(c => c.Clip != null && (c.Clip.Bounds.Height < c.Element.ActualHeight - 0.5 || c.Clip.Bounds.Width < c.Element.ActualWidth - 0.5))
            .Select(c => $"{(c.Element as TextBlock)?.Text ?? c.Element.GetType().Name} {c.Clip.Bounds.Width:0}x{c.Clip.Bounds.Height:0} of {c.Element.ActualWidth:0}x{c.Element.ActualHeight:0}").ToList();

    public static bool Shown(UIElement element)
    {
        for (DependencyObject at = element; at != null; at = VisualTreeHelper.GetParent(at))
            if (at is UIElement e && e.Visibility != Visibility.Visible)
                return false;
        return true;
    }

    public static IEnumerable<DependencyObject> Descendants(DependencyObject at)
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
}

// ((Rework Q1.6) The strip's model as the Fleet's docked panel binds it at its root (StrategyViewModel, which needs the game): the panel shown,
// its X, the Fleet's view model. Public, as Noesis binds only to public types.)
public sealed class FleetHostStandIn : DynamicCampaignMod.UI.Kit.Observable
{
    public Visibility FleetVisibility { get; set; } = Visibility.Visible;
    public System.Windows.Input.ICommand CloseCommand { get; set; }
    public object Fleet { get; set; }
}
