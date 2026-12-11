using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using Path = System.IO.Path;

// ((1.0.1 rq-speed) The task force panel's Overview with the telegraph switch under its Speed line: the view parsed by the
// game's Noesis as the mod reads it (its includes expanded, the shared StripStyles for the switch), laid out at the panel's 600 with its lines
// stood in (TaskForceDetailsViewModel needs the game): the switch in the value's column right under Speed, its three steps whole and on one row
// (no Flank on the map since 1.0.1), the chosen one on, the note under it, the lines after Speed below it; no Noesis error.
internal static class TaskForceDetailsSpeedTests
{
    private static string Repo => typeof(TestPaths).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "RepoDir").Value;

    public sealed class Line
    {
        public string Label { get; set; }
        public string Value { get; set; }
        public string Lead { get; set; } = "";
        public string Tip { get; set; }
        public bool Strong { get; set; }
    }

    public sealed class PanelStandIn
    {
        public double ContentMaxHeight { get; set; } = 900;
        public Visibility BodyVisibility { get; set; } = Visibility.Visible;
        public Visibility OverviewVisibility { get; set; } = Visibility.Visible;
        public Visibility GoneVisibility { get; set; } = Visibility.Collapsed;
        public Visibility CommanderVisibility { get; set; } = Visibility.Collapsed;
        public Visibility AutomationVisibility { get; set; } = Visibility.Collapsed;
        public Visibility ShipsVisibility { get; set; } = Visibility.Collapsed;
        public Visibility AirVisibility { get; set; } = Visibility.Collapsed;
        public Visibility SupplyVisibility { get; set; } = Visibility.Collapsed;
        public Visibility CommanderSectionVisibility { get; set; } = Visibility.Collapsed;
        public Visibility UnitAwardsVisibility { get; set; } = Visibility.Collapsed;
        public ObservableCollection<Line> OverviewLines { get; } = new ObservableCollection<Line>();
        public ObservableCollection<Line> OverviewLinesBelow { get; } = new ObservableCollection<Line>();
        public ObservableCollection<SwitchChoice> SpeedSteps { get; } = new ObservableCollection<SwitchChoice>();
        public string SpeedStepsNote { get; set; }
        public Visibility SpeedStepsVisibility { get; set; } = Visibility.Visible;
        public string FuelText { get; set; } = "Fuel 72 %";
        public string WeaponsText { get; set; } = "Weapons 96 % (average)";
        public double SummaryBarTotal { get; set; } = 200;
        public double FuelBar { get; set; } = 144;
        public double WeaponsBar { get; set; } = 192;
    }

    public static void TheTelegraphSwitchSitsUnderTheSpeedLine()
    {
        string ui = Path.Combine(Repo, "src", "UI");
        string Read(string name) => Directory.GetFiles(ui, name, SearchOption.AllDirectories).Select(File.ReadAllText).FirstOrDefault();
        string xaml = XamlInclude.Expand(Read("TaskForceDetails.xaml"), Read);
        lock (DynamicCampaignMod.Plugin.Problems)
            DynamicCampaignMod.Plugin.Problems.Clear();
        // The widest steps a ship has (a fast one's 2-digit knots), and a long pacer's name in the note.
        foreach (string note in new[] { "Full burns fuel faster", "Admiral Vinogradov sets the pace · Full burns fuel faster" })
        {
            var model = new PanelStandIn { SpeedStepsNote = note };
            model.OverviewLines.Add(new Line { Label = "Where", Value = "At sea, 24 kn, course 045° to Sasebo 12:50" });
            model.OverviewLines.Add(new Line { Label = "Sector", Value = "Tsushima Strait · Seventh Fleet" });
            model.OverviewLines.Add(new Line { Label = "Mission", Value = "Patrol Tsushima Strait" });
            model.OverviewLines.Add(new Line { Label = "Speed", Value = "24 kn" });
            model.OverviewLinesBelow.Add(new Line { Label = "Weather", Value = "Overcast · NW 18 kn · sea state 4" });
            model.OverviewLinesBelow.Add(new Line { Label = "Supplied from", Value = "Fleet base Sasebo · nearest port Pusan, 64 nm" });
            string[] steps = { "Half 22", "Standard 33", "Full 44" };
            foreach (string step in steps)
                model.SpeedSteps.Add(new SwitchChoice(step, null, step, on: step.StartsWith("Full")));
            var root = (FrameworkElement)GUI.ParseXaml(xaml);
            root.DataContext = model;
            View view = GUI.CreateView(root);
            view.SetSize(620, 900);
            double time = 0;
            Layout.Settle(view, root, ref time);
            string where = $"the Overview with \"{note}\"";

            var buttons = Layout.Descendants(root).OfType<Button>().Where(b => Layout.Shown(b) && b.DataContext is SwitchChoice).ToList();
            Assert.True(buttons.Count == 3, $"{where}: the three steps ({buttons.Count})");
            var box = (FrameworkElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(buttons[0])));
            while (box != null && !(box is StackPanel s && s.Orientation == Orientation.Vertical && s.Margin.Left == 104))
                box = VisualTreeHelper.GetParent(box) as FrameworkElement;
            Assert.True(box != null, $"{where}: the switch's box in the value's column");
            var overview = (StackPanel)box.Parent;
            int at = overview.Children.IndexOf(box);
            Assert.True(at == 1 && overview.Children[0] is ItemsControl above && above.Items.Count == 4 && overview.Children[2] is ItemsControl below && below.Items.Count == 2,
                        $"{where}: under Speed, the lines after it below ({at})");
            double top = buttons.Min(b => b.PointToScreen(new Point(0, 0)).Y);
            Assert.True(buttons.All(b => Math.Abs(b.PointToScreen(new Point(0, 0)).Y - top) < 0.5), $"{where}: one row");
            var label = Layout.Descendants(box).OfType<TextBlock>().FirstOrDefault(t => t.Text == note);
            Assert.True(label != null && label.PointToScreen(new Point(0, 0)).Y > top + 20, $"{where}: the note under the steps");
            Assert.True(buttons.All(b => b.PointToScreen(new Point(0, 0)).X + b.ActualWidth <= overview.PointToScreen(new Point(0, 0)).X + overview.ActualWidth + 0.5),
                        $"{where}: inside the column");
            Layout.Check(overview, where);
        }
        lock (DynamicCampaignMod.Plugin.Problems)
        {
            // (The stand-in has only the Overview's members: the rest's bindings fail by design; the markup's own errors are what count.)
            List<string> errors = DynamicCampaignMod.Plugin.Problems.Where(p => p.StartsWith("Noesis Error") && !p.Contains("[Binding]")).ToList();
            Assert.True(errors.Count == 0, $"the view: {string.Join(" | ", errors.Take(3))}");
            DynamicCampaignMod.Plugin.Problems.Clear();
        }
    }
}
