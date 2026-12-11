using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Sim
{
    // (The other units were inaccessible behind the top unit) What a click on a stack of map symbols selects: a
    // click on the selected one, or on one lying on it, goes to the next of those lying within StackPx of it, then round again. The screen
    // positions are the UI's (UI/Map/StackCycle), in a fixed order.
    internal static class MapStack
    {
        // A click this near a symbol's middle is on it (the symbols are about 28 px across); symbols this near each other are a stack.
        public const double ClickPx = 16, StackPx = 6;

        // The index in `items` to select after a click at (`clickX`, `clickY`) with `selected` the one selected; -1: no stack there, the game's
        // own click goes on.
        public static int Next(IReadOnlyList<(double X, double Y)> items, int selected, double clickX, double clickY)
        {
            if (selected < 0 || selected >= items.Count)
                return -1;
            (double X, double Y) on = items[selected];
            // (The symbol nearest the click is the one clicked. A neighbour just off the stack stays the game's click.)
            int clicked = -1;
            double nearest = ClickPx * ClickPx;
            for (int i = 0; i < items.Count; i++)
            {
                double d = (items[i].X - clickX) * (items[i].X - clickX) + (items[i].Y - clickY) * (items[i].Y - clickY);
                if (d <= nearest)
                    (clicked, nearest) = (i, d);
            }
            if (clicked < 0 || !Near(items[clicked].X, items[clicked].Y, on.X, on.Y, StackPx))
                return -1;
            int first = -1, next = -1;
            for (int i = 0; i < items.Count; i++)
            {
                if (i == selected || !Near(items[i].X, items[i].Y, on.X, on.Y, StackPx))
                    continue;
                if (first < 0)
                    first = i;
                if (next < 0 && i > selected)
                    next = i;
            }
            return next >= 0 ? next : first;
        }

        private static bool Near(double x0, double y0, double x1, double y1, double px) =>
            (x0 - x1) * (x0 - x1) + (y0 - y1) * (y0 - y1) <= px * px;
    }
}
