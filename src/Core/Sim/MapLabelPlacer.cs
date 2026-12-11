namespace DynamicCampaignMod.Core.Sim
{
    // ((Rework Q4.5) Where a map label stands beside its symbol: pure, in pixels from the symbol's point at any zoom (y down). (The label overlap
    // solution removed: it could push Amsterdam's label into Italy) Labels are no longer moved apart: each stands at its home,
    // beside its own symbol, whatever it overlaps. Kept for the boxes the map lays out from it: a group's name over its symbol, its flag before it
    // (UI/Map/MapLabelLook), and a port's row of flags left of its icon (UI/Map/CommandMarkerLayer).
    internal static class MapLabelPlacer
    {
        public enum Side
        {
            Above,
            Left,
        }

        public sealed class Label
        {
            // The half size of its symbol and the gaps from it; the label's own size; the side it stands on.
            public double SymW, SymH, GapX = 2, GapY = 3.75;
            public double W, H;
            public Side Home = Side.Above;
            // Its box's corner from the symbol's point (AtHome).
            public double Left, Top;
        }

        // Its box's corner set for its size.
        public static void AtHome(Label label) => Home(label, out label.Left, out label.Top);

        private static void Home(Label l, out double left, out double top)
        {
            if (l.Home == Side.Left)
                (left, top) = (-l.SymW - l.GapX - l.W, -l.H / 2);
            else
                (left, top) = (-l.W / 2, -l.SymH - l.GapY - l.H);
        }
    }
}
