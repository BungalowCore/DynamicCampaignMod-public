using DynamicCampaignMod.Core.Sim;
using Noesis;
using Color = Noesis.Color;

namespace DynamicCampaignMod.UI.Map
{
    // ((Rework Q4.5) How a group's name looks, on the game's own TextBlock (the Name of its map template): the lighter blue
    // #9cc4ee, the enemy's #f2b0a8, a 3 px #141a20 halo, at the Options' label size, over its symbol (MapLabelPlacer's home). The text stays bound to the
    // group's Name, so a label shows no more than the game's does. A lost contact's fade (MapMirror.Fade: the game's brush, in 5 % steps, which the
    // template's text no longer draws with) carried by the brushes: one set, made once, nothing per frame.
    internal static class MapLabelLook
    {
        private const int Steps = 21;
        private static readonly SolidColorBrush[] Ours = new SolidColorBrush[Steps], Enemy = new SolidColorBrush[Steps], Haloes = new SolidColorBrush[Steps];

        private static SolidColorBrush Of(SolidColorBrush[] set, int step, byte r, byte g, byte b)
        {
            step = System.Math.Max(0, System.Math.Min(Steps - 1, step));
            return set[step] ??= new SolidColorBrush(Color.FromArgb(255, r, g, b)) { Opacity = step >= Steps - 1 ? 1 : System.Math.Max(0.05f, step / 20f) };
        }

        public static SolidColorBrush NameBrush(bool ours, int step) =>
            ours ? Of(Ours, step, MapLabelSet.OursR, MapLabelSet.OursG, MapLabelSet.OursB) : Of(Enemy, step, MapLabelSet.EnemyR, MapLabelSet.EnemyG, MapLabelSet.EnemyB);

        public static SolidColorBrush HaloBrush(int step) => Of(Haloes, step, MapLabelSet.HaloR, MapLabelSet.HaloG, MapLabelSet.HaloB);

        // The game's text in the labels' look; its transform from now on ours (the template's 20 px up is its home).
        public static void Restyle(TextBlock text, bool ours, int step, TranslateTransform move)
        {
            Tint(text, ours, step);
            text.StrokeThickness = (float)MapLabelSet.HaloPx;
            text.RenderTransform = move;
        }

        public static void Tint(TextBlock text, bool ours, int step)
        {
            text.Foreground = NameBrush(ours, step);
            text.Stroke = HaloBrush(step);
        }

        // A group's parts where its label stands: the text (centred on the template's column, whose top is the symbol's: GroupParts) and the
        // flag's box. The size and place already set (MapLabelPlacer.AtHome).
        public static void Stand(TranslateTransform text, TranslateTransform flag, MapLabelPlacer.Label label, double textW, double textH, double flagW, double flagH)
        {
            var (textX, textY, flagX, flagY) = GroupParts(label, textW, textH, flagW, flagH);
            text.X = (float)textX;
            text.Y = (float)textY;
            if (flag != null)
            {
                flag.X = (float)flagX;
                flag.Y = (float)flagY;
            }
        }

        // In the template's grid: its text centred at the symbol, its top (and our host of no size) at the top of the 22.5 px symbol.
        public static (double TextX, double TextY, double FlagX, double FlagY) GroupParts(MapLabelPlacer.Label label, double textW, double textH, double flagW, double flagH)
        {
            double gap = flagW > 0 && textW > 0 ? MapLabelSet.FlagGap : 0, middle = label.Top + label.H / 2;
            return (label.Left + flagW + gap + textW / 2, middle - textH / 2 + MapLabelSet.GroupSymbolHalf,
                    label.Left, middle - flagH / 2 + MapLabelSet.GroupSymbolHalf);
        }

        // ((Q4.5) A base's row, symbol and name beside it, the hit area on those two and not on the row.)
        public static StackPanel BaseRow(Panel symbol, Panel label, bool left)
        {
            symbol.Background = HitBack;
            label.Background = HitBack;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(left ? label : symbol);
            row.Children.Add(left ? symbol : label);
            return row;
        }

        private static readonly SolidColorBrush HitBack = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));

        // The name in a group's item of the game's template: the text bound to it.
        public static TextBlock FindName(DependencyObject item, object group, string name)
        {
            var stack = new System.Collections.Generic.Stack<DependencyObject>();
            stack.Push(item);
            while (stack.Count > 0)
            {
                DependencyObject at = stack.Pop();
                if (at is TextBlock text && text.DataContext == group && text.Text == name)
                    return text;
                int count = VisualTreeHelper.GetChildrenCount(at);
                for (int i = 0; i < count; i++)
                    if (VisualTreeHelper.GetChild(at, i) is DependencyObject child)
                        stack.Push(child);
            }
            return null;
        }
    }
}
