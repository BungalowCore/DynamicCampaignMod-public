using System;

namespace DynamicCampaignMod.Core.State
{
    // Where a window was left (0.24.1, F6), in the window host's units, kept in the options by the window's kind. Width and Height
    // are only kept for a window the player can resize (0: not kept).
    internal sealed class WindowSpot
    {
        public float X, Y, Width, Height;
    }

    // Where the mod's windows go on screen (0.24.1, F6; the pure part of UI/Kit/WindowService, tested). A window is placed again
    // each time its real size is known, and always fully inside the host: the first layout reports a size the content then outgrows
    // (AIR OPS ran off the bottom-right at 1080p), a remembered spot may belong to another resolution or UI scale, and a window
    // larger than the host is capped to it (its template scrolls the content).
    internal static class WindowPlacement
    {
        // Size limit to give a window so that it never outgrows the host: its own limit (infinity: none) or the host's, the smaller.
        public static float Cap(float limit, float host) => Math.Min(limit > 0 ? limit : float.PositiveInfinity, Math.Max(1, host));

        // The place for a window of this size: `autoDock` at the bottom-right corner (or the centre) of the host, else where it is
        // (x, y), moved the least that brings it fully inside. A window larger than the host is capped to it first, so it
        // always fits. Returns the position and the (capped) size. (0.25, the MISSION panel) `rightGap`: docked at the bottom that far
        // left of the right edge, beside the windows docked in the corner (AIR OPS, the task force panel) rather than on top of them; on
        // a host too narrow for it, at the left edge. ((Rework F6: the MISSION panel's title sat over the top bar's rank)
        // `top`: the band at the top a window never covers (the campaign screen's top bar, WindowService.TopBarHeight); a window taller
        // than the rest is capped to it.)
        public static (float X, float Y, float Width, float Height) Place(float x, float y, float width, float height, float hostWidth, float hostHeight, bool autoDock, bool center,
            float rightGap = 0, float top = 0, float leftGap = 0)
        {
            top = Math.Max(0, Math.Min(top, hostHeight / 2));
            width = Math.Max(0, Math.Min(width, hostWidth));
            height = Math.Max(0, Math.Min(height, hostHeight - top));
            if (autoDock)
            {
                // ((Rework Q1.0) `leftGap`: centred in what the band on the left leaves (the strip panels' windows beside the left strip), as far
                // left as the host allows when it is too narrow.)
                leftGap = Math.Max(0, Math.Min(leftGap, hostWidth - width));
                x = center ? leftGap + (hostWidth - leftGap - width) / 2 : hostWidth - width - Math.Max(0, rightGap);
                y = center ? top + (hostHeight - top - height) / 2 : hostHeight - height;
            }
            x = Math.Max(0, Math.Min(x, hostWidth - width));
            y = Math.Max(top, Math.Min(y, hostHeight - height));
            return (x, y, width, height);
        }

        // ((Tutorial lessons: the lesson card dragged by its header strip) Where a frameless window dragged by its handle goes:
        // where it was when pressed, moved as far as the mouse since (host units); Place then keeps it fully inside the host.
        public static (float X, float Y) Dragged(float x0, float y0, float dx, float dy) =>
            (float.IsNaN(x0) ? 0 : x0 + dx, float.IsNaN(y0) ? 0 : y0 + dy);

        // Whether a window at this place is fully inside the host (a pixel of slack for float noise).
        public static bool IsInside(float x, float y, float width, float height, float hostWidth, float hostHeight) =>
            x >= -1 && y >= -1 && x + width <= hostWidth + 1 && y + height <= hostHeight + 1;

        // ((F20) WindowPlacement.Pinned, the Shipyard's column moved down every frame as the whole panel scrolled, is gone
        // (0.25.1 TEST G4): the catalogue scrolls in its own ScrollViewer, the column stays put (UI/Strategy/StrategyBar.xaml).)
    }
}
