using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.UI.Map;
using Noesis;

// ((Rework Q4.5) The map labels' look on real Noesis: the game's MapUnits item template, copied from its CampaignMapView.xaml as far as a name is concerned
// (the group's grid, its icon's place, the name bound to the group and drawn with its brush, 20 px up, the transparent square), each group an item of an
// ItemsControl as in the game. Every name over its own symbol, never moved apart: tests/Core.Tests/MapLabelTests.)
public static class MapLabelLookTests
{
    public sealed class Unit : INotifyPropertyChanged
    {
        private string _name;
        public event PropertyChangedEventHandler PropertyChanged;

        public string Name
        {
            get => _name;
            set
            {
                _name = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Name)));
            }
        }

        public Brush UnitColorBrush { get; set; } = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x40, 0xA0));
    }

    private const string Template = "<ItemsControl xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
        + "<ItemsControl.Template><ControlTemplate><ItemsPresenter/></ControlTemplate></ItemsControl.Template>"
        + "<ItemsControl.ItemTemplate><DataTemplate><Canvas Width=\"300\" Height=\"100\"><Grid x:Name=\"Group\" Canvas.Left=\"100\" Canvas.Top=\"50\">"
        + "<Grid.RenderTransform><TranslateTransform Y=\"-11.25\"/></Grid.RenderTransform>"
        + "<Border Width=\"22.5\" Height=\"22.5\" HorizontalAlignment=\"Center\"/>"
        + "<TextBlock Text=\"{Binding Name}\" HorizontalAlignment=\"Center\" Foreground=\"{Binding UnitColorBrush}\"><TextBlock.RenderTransform><TranslateTransform Y=\"-20\"/></TextBlock.RenderTransform></TextBlock>"
        + "<Rectangle Width=\"22.5\" Height=\"22.5\" Fill=\"Transparent\"/>"
        + "</Grid></Canvas></DataTemplate></ItemsControl.ItemTemplate></ItemsControl>";

    private static (View View, ItemsControl Items, List<Unit> Units) Scene(params string[] names)
    {
        var items = (ItemsControl)GUI.ParseXaml(Template);
        List<Unit> units = names.Select(n => new Unit { Name = n }).ToList();
        items.ItemsSource = new ObservableCollection<Unit>(units);
        var root = new Grid();
        root.Children.Add(items);
        View view = GUI.CreateView(root);
        view.SetSize(800, 600);
        view.Update(0.1);
        return (view, items, units);
    }

    private static Color Solid(Brush brush) => ((SolidColorBrush)brush).Color;

    // A new group's name found by its item's container alone, restyled: the exact colours and halo; its text still the group's, a rename shown; the fade carried.
    public static void TheGamesNameRestyledInPlace()
    {
        var (view, items, units) = Scene("Wolf 1", "Unknown aircraft");
        var texts = new List<TextBlock>();
        foreach (Unit unit in units)
        {
            var container = items.ItemContainerGenerator.ContainerFromItem(unit) as DependencyObject;
            Assert.True(container != null, "its container");
            TextBlock text = MapLabelLook.FindName(container, unit, unit.Name);
            Assert.True(text != null && VisualTreeHelper.GetParent(text) is Grid, "its name, in the group's grid");
            texts.Add(text);
        }
        Assert.True(MapLabelLook.FindName(items.ItemContainerGenerator.ContainerFromItem(units[0]) as DependencyObject, units[1], units[1].Name) == null, "only its own");
        var move = new TranslateTransform();
        MapLabelLook.Restyle(texts[0], true, 20, move);
        MapLabelLook.Restyle(texts[1], false, 20, new TranslateTransform());
        view.Update(0.2);
        Color blue = Solid(texts[0].Foreground), red = Solid(texts[1].Foreground), halo = Solid(texts[0].Stroke);
        Assert.True(Hex(blue) == "#9CC4EE" && blue.A == 255, $"ours {Hex(blue)}");
        Assert.True(Hex(red) == "#F2B0A8", $"the enemy's {Hex(red)}");
        Assert.True(Hex(halo) == "#141A20" && Hex(Solid(texts[1].Stroke)) == "#141A20" && texts[0].StrokeThickness == 3 && texts[0].Foreground.Opacity == 1, $"the halo {Hex(halo)}, {texts[0].StrokeThickness}");
        Assert.True(ReferenceEquals(texts[0].RenderTransform, move), "its transform ours");
        units[0].Name = "Wolf 1 (seen 13:00Z)";
        view.Update(0.3);
        Assert.True(texts[0].Text == "Wolf 1 (seen 13:00Z)", "still the group's name");
        MapLabelLook.Tint(texts[1], false, 7);
        Assert.True(Math.Abs(texts[1].Foreground.Opacity - 0.35f) < 1e-3 && Math.Abs(texts[1].Stroke.Opacity - 0.35f) < 1e-3 && Hex(Solid(texts[1].Foreground)) == "#F2B0A8", "a lost contact fades, name and halo");
        Assert.True(ReferenceEquals(MapLabelLook.NameBrush(true, 20), MapLabelLook.NameBrush(true, 20)), "one brush a step");
        Done(view);
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    // Where the name really is in the grid once laid out: its box over the symbol, with and without a flag, at every label size; its flag before it, the
    // space between; the grid's symbol where it was.
    public static void TheNameStandsOverItsSymbol()
    {
        foreach (double factor in new[] { 0.85, 1, 1.25 })
            foreach (double flagW in new[] { 0.0, 16.0 })
                {
                    var (view, items, units) = Scene("Escort Flotilla 2");
                    var container = (DependencyObject)items.ItemContainerGenerator.ContainerFromItem(units[0]);
                    TextBlock text = MapLabelLook.FindName(container, units[0], units[0].Name);
                    var grid = (Grid)VisualTreeHelper.GetParent(text);
                    var move = new TranslateTransform();
                    MapLabelLook.Restyle(text, true, 20, move);
                    text.FontSize = (float)(MapLabelSet.GroupSize * factor);
                    view.Update(0.2);
                    text.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
                    double textW = text.DesiredSize.Width, textH = text.DesiredSize.Height, flagH = flagW > 0 ? 9 : 0;
                    Assert.True(textW > 40, $"the font measures: {textW}");
                    MapLabelPlacer.Label label = MapLabelSet.Group(textW, textH, flagW, flagH);
                    MapLabelPlacer.AtHome(label);
                    Assert.True(label.Top + label.H <= -MapLabelSet.GroupSymbolHalf && Math.Abs(label.Left + label.W / 2) < 1e-9, "over the symbol, centred");
                    var flagMove = new TranslateTransform();
                    var over = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
                    var flag = new Rectangle { Width = (float)flagW, Height = (float)flagH, RenderTransform = flagMove };
                    over.Children.Add(flag);
                    grid.Children.Add(over);
                    MapLabelLook.Stand(move, flagMove, label, textW, textH, flagW, flagH);
                    view.Update(0.3);
                    Point origin = grid.PointToScreen(new Point(0, 0)), textAt = text.PointToScreen(new Point(0, 0)), flagScreen = flag.PointToScreen(new Point(0, 0));
                    var inGrid = (X: (double)textAt.X - origin.X, Y: (double)textAt.Y - origin.Y);
                    var flagAt = (X: (double)flagScreen.X - origin.X, Y: (double)flagScreen.Y - origin.Y);
                    double anchorX = grid.ActualWidth / 2, anchorY = MapLabelSet.GroupSymbolHalf;
                    double textLeft = label.Left + flagW + (flagW > 0 ? MapLabelSet.FlagGap : 0), middle = label.Top + label.H / 2;
                    string where = $"{factor} {flagW}";
                    Assert.True(Math.Abs(inGrid.X - anchorX - textLeft) < 0.75, $"{where}: the text at {inGrid.X - anchorX}, wanted {textLeft}");
                    Assert.True(Math.Abs(inGrid.Y - anchorY + textH / 2 - middle) < 0.75, $"{where}: its top at {inGrid.Y - anchorY}, wanted {middle - textH / 2}");
                    if (flagW > 0)
                    {
                        Assert.True(Math.Abs(flagAt.X - anchorX - label.Left) < 0.75, $"{where}: the flag at {flagAt.X - anchorX}, wanted {label.Left}");
                        Assert.True(Math.Abs(flagAt.X + flagW + MapLabelSet.FlagGap - inGrid.X) < 0.75, $"{where}: the flag before the name");
                        Assert.True(Math.Abs(flagAt.Y + flagH / 2 - (inGrid.Y + textH / 2)) < 0.75, $"{where}: at the text's height");
                    }
                    Done(view);
                }
    }

    // A base's row on real Noesis: the name and the icon take the clicks, and only they (a name moved by its transform takes its hit area with it).
    public static void ABaseRowIsHitOnNameAndIcon()
    {
        var symbol = new Grid { Width = 27, Height = 27 };
        var move = new TranslateTransform();
        var label = new StackPanel { RenderTransform = move };
        label.Children.Add(new TextBlock { Text = "MAIZURU", FontSize = 12 });
        StackPanel row = MapLabelLook.BaseRow(symbol, label, false);
        row.HorizontalAlignment = HorizontalAlignment.Left;
        row.VerticalAlignment = VerticalAlignment.Top;
        var root = new Grid();
        root.Children.Add(row);
        View view = GUI.CreateView(root);
        view.SetSize(800, 600);
        view.Update(0.1);
        DependencyObject Hit(float x, float y) => VisualTreeHelper.HitTest(root, new Point(x, y)).VisualHit;
        bool InRow(DependencyObject v) => v != null && (ReferenceEquals(v, symbol) || ReferenceEquals(v, label) || VisualTreeHelper.GetParent(v) == label);
        Assert.True(InRow(Hit(40, 7)) && InRow(Hit(10, 10)), "at home: name and icon");
        move.X = 200;
        move.Y = 200;
        view.Update(0.2);
        Assert.True(!InRow(Hit(40, 7)), "the empty slot: nothing");
        Assert.True(InRow(Hit(240, 207)), "the moved name");
        Assert.True(InRow(Hit(10, 10)), "the icon");
        Done(view);
    }

    // The estimate, used only for a name not measured yet, near the real size at the three label sizes: a real campaign's place names in capitals,
    // as the old placement test measured them.
    public static void TheEstimateIsNearTheRealSize()
    {
        CampaignSim sim = TestWorld.NewSim();
        List<string> names = sim.State.Definition.bases.Select(b => b.name.ToUpperInvariant()).Where(n => n != "").Distinct().Take(60).ToList();
        Assert.True(names.Count > 10, $"{names.Count} names");
        foreach (double factor in new[] { 0.85, 1, 1.25 })
            foreach (string name in names)
            {
                var probe = new TextBlock { Text = name, FontSize = (float)(MapLabelSet.GroupSize * factor) };
                probe.Measure(new Size(float.PositiveInfinity, float.PositiveInfinity));
                var (estimate, _) = MapLabelSet.TextSize(name, MapLabelSet.GroupSize * factor);
                Assert.True(probe.DesiredSize.Width > 0 && probe.DesiredSize.Width < estimate * 1.3 && probe.DesiredSize.Width > estimate * 0.7, $"{name}: {probe.DesiredSize.Width} real, {estimate} estimated");
            }
    }

    // What a label costs Noesis each frame, the moving view: before (the game's plain name) and after (the halo), the same groups moving; the figures reported.
    public static void PerfOfAFrame()
    {
        string[] names = Enumerable.Range(0, 120).Select(i => $"Task Group {i}").ToArray();
        double Run(bool restyled)
        {
            var (view, items, units) = Scene(names);
            var grids = new List<Grid>();
            foreach (Unit unit in units)
            {
                var container = (DependencyObject)items.ItemContainerGenerator.ContainerFromItem(unit);
                TextBlock text = MapLabelLook.FindName(container, unit, unit.Name);
                grids.Add((Grid)VisualTreeHelper.GetParent(text));
                if (restyled)
                    MapLabelLook.Restyle(text, true, 20, new TranslateTransform { Y = -20 });
            }
            double time = 0.2;
            view.Update(time);
            var timer = Stopwatch.StartNew();
            const int frames = 200;
            for (int frame = 0; frame < frames; frame++)
            {
                for (int i = 0; i < grids.Count; i++)
                    Canvas.SetLeft(grids[i], 100 + frame % 7);
                view.Update(time += 0.016);
            }
            double ms = timer.Elapsed.TotalMilliseconds / frames;
            Done(view);
            return ms;
        }
        Run(false);
        double before = Run(false), after = Run(true);
        Console.WriteLine($"      Noesis update, 120 groups moving: the game's name {before:0.000} ms a frame, restyled {after:0.000} ms a frame");
        Assert.True(after < before * 1.5 + 0.5, $"{after} against {before}");
    }

    private static void Done(View view)
    {
        view.Content?.GetType();
        Assert.True(DynamicCampaignMod.Plugin.Problems.Count == 0, string.Join("; ", DynamicCampaignMod.Plugin.Problems));
    }
}
