using System.Linq;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework Q4.1) The bottom bar as an overlay on the campaign screen's root grid. The game's second row stays 30 high (its log
    // toggle's image binds Children[3].ActualHeight: never an Auto row, and nothing inserted before that child); the bar and a plate the screen's
    // width lie over the foot of the map, row 0 spanning both, so the map neither moves nor resizes and its bottom 22 px are covered. The plate
    // goes before the log toggle, so the toggle stays on it and no notch shows above it; the bar on top of everything, in the first column.)
    internal static class BottomBarOverlay
    {
        // (Its height one figure with the strip's sums: Core/Sim/TopBarView.BottomBarHeight.)
        public const float Height = (float)Core.Sim.TopBarView.BottomBarHeight, Row = 30;

        public static void Attach(Grid root, FrameworkElement view, FrameworkElement plate)
        {
            plate.Height = Height;
            plate.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetRow(plate, 0);
            Grid.SetRowSpan(plate, 2);
            Grid.SetColumnSpan(plate, 2);
            UIElement logToggle = root.Children.OfType<ToggleButton>().FirstOrDefault(c => Grid.GetRow(c) == 1 && Grid.GetColumn(c) == 1);
            root.Children.Insert(logToggle != null ? root.Children.IndexOf(logToggle) : root.Children.Count, plate);
            Grid.SetRow(view, 0);
            Grid.SetRowSpan(view, 2);
            Grid.SetColumn(view, 0);
            root.Children.Add(view);
        }
    }
}
