using System.Runtime.CompilerServices;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // (Rework F6: the inner choices ScrollViewer took the wheel even at its end) A scroll area inside a
    // scrolling panel (the MISSION panel's pick lists inside its body): the wheel scrolls the inner list while it can, and once the list is
    // at its top (wheel up) or bottom (wheel down), or has nothing to scroll, the outer panel scrolls instead. Attached once per pair.
    internal static class WheelHandOff
    {
        // (A wheel notch is 120; the outer panel moves this many units per notch, as a ScrollViewer's own wheel does, about three lines.)
        public const double UnitsPerNotch = 48;

        private static readonly ConditionalWeakTable<ScrollViewer, object> Attached = new ConditionalWeakTable<ScrollViewer, object>();

        public static void Attach(ScrollViewer inner, ScrollViewer outer)
        {
            if (inner == null || outer == null || ReferenceEquals(inner, outer) || Attached.TryGetValue(inner, out _))
                return;
            Attached.Add(inner, outer);
            inner.PreviewMouseWheel += (sender, args) =>
            {
                bool up = args.Delta > 0;
                bool atEnd = inner.ScrollableHeight <= 0 || (up ? inner.VerticalOffset <= 0.5 : inner.VerticalOffset >= inner.ScrollableHeight - 0.5);
                if (!atEnd)
                    return;
                outer.ScrollToVerticalOffset((float)System.Math.Max(0, System.Math.Min(outer.ScrollableHeight, outer.VerticalOffset - args.Delta / 120.0 * UnitsPerNotch)));
                args.Handled = true;
            };
        }
    }
}
