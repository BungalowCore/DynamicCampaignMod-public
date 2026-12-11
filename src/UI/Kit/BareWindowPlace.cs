using System;
using System.Globalization;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Tutorial fixes; in the first in-game test of the lessons no lesson panel showed)
    // How a window with no frame of the game's (WindowLayout.Bare: the lesson card, the Options) is put at its place, and what the log says of
    // it. The cause it replaces: such a window was placed by its Margin. The game's windows panel (CampaignView.xaml: an ItemsControl with a
    // plain Grid, in the view's cell 0,0) is 30 units narrower than the view the window service docks in, and a Left/Top child with a left
    // margin is measured in the panel's width less that margin: docked at the right edge the card got 30 less than it wanted, was docked again
    // by its smaller size, and so lost 30 a round until it had no width at all (16 rounds from 468), after which Place left it alone for good.
    // The log of that session: the card opened, no error, nothing on screen.
    // Now: the window's own TranslateTransform, the game's own mechanism one level up (its template moves its root Grid by one, bound to the
    // window's X and Y; a frameless template has none, so X and Y alone do nothing). A render transform takes no part in layout: the window is
    // measured at the panel's origin with the whole panel to grow in, so its size can never depend on its place, and it is drawn, hit and
    // dragged where the transform puts it. Its Margin is kept at zero. Pure Noesis (no game type), so tests/UI.Tests lays a card out with it in
    // a panel shaped like the game's (LessonPanelViewModelTests.TheCardKeepsItsSizeWhereTheWindowServicePutsIt).
    internal static class BareWindowPlace
    {
        // The window's own transform, put on it once as it is made.
        public static TranslateTransform Attach(FrameworkElement window)
        {
            var move = new TranslateTransform();
            window.RenderTransform = move;
            return move;
        }

        // The window drawn at x, y of the panel that holds it (the host's units): by `move` alone, its margin none.
        public static void Move(FrameworkElement window, TranslateTransform move, float x, float y)
        {
            Thickness margin = window.Margin;
            if (margin.Left != 0 || margin.Top != 0 || margin.Right != 0 || margin.Bottom != 0)
                window.Margin = new Thickness(0);
            if (Math.Abs(move.X - x) >= 0.01f)
                move.X = x;
            if (Math.Abs(move.Y - y) >= 0.01f)
                move.Y = y;
        }

        // Where the window's top-left corner really is in `area` (the window host's element), through every transform between them: what is
        // drawn, whatever was meant. Null when it can't be asked (not in the area's tree).
        public static Point? CornerIn(FrameworkElement window, UIElement area)
        {
            try
            {
                if (window == null || area == null || VisualTreeHelper.GetParent(window) == null)
                    return null;
                return window.TranslatePoint(new Point(0, 0), area);
            }
            catch (Exception)
            {
                return null;
            }
        }

        // Null when a window of this size with its corner there lies inside the host (a pixel of slack); else what is wrong, in words.
        public static string Fault(float x, float y, float width, float height, float hostWidth, float hostHeight)
        {
            if (width <= 0 || height <= 0)
                return "has no size";
            return Core.State.WindowPlacement.IsInside(x, y, width, height, hostWidth, hostHeight) ? null : "lies outside the host";
        }

        // One log line of everything that decides whether the window is seen: where it was put and by what, its size and the size it asked for,
        // the room it has, and whether it is shown at all. `view` is its content; a view's parts named Card and Folded (the lesson card's two
        // faces) are told too.
        public static string Describe(FrameworkElement window, TranslateTransform move, FrameworkElement view, UIElement area, float x, float y, float hostWidth, float hostHeight,
            bool hosted, double scale)
        {
            Thickness m = window.Margin;
            Size wants = window.DesiredSize;
            DependencyObject parent = null;
            try
            {
                parent = VisualTreeHelper.GetParent(window);
            }
            catch (Exception)
            {
                // (Told as not in the tree.)
            }
            string room = parent is FrameworkElement p ? $"{p.GetType().Name} {N(p.ActualWidth)}x{N(p.ActualHeight)}" : parent != null ? parent.GetType().Name : "none";
            Point? corner = CornerIn(window, area);
            string screen;
            try
            {
                Point pixel = window.PointToScreen(new Point(0, 0));
                screen = $"{N(pixel.X)},{N(pixel.Y)} px";
            }
            catch (Exception)
            {
                screen = "unknown";
            }
            string parts = "";
            if (view != null)
                foreach (string name in new[] { "Card", "Folded" })
                    if (view.FindName(name) is FrameworkElement part)
                        parts += $", {name.ToLowerInvariant()} {part.Visibility} {N(part.ActualWidth)}x{N(part.ActualHeight)}";
            return $"at {N(x)},{N(y)} by its transform {(move == null ? "none" : $"{N(move.X)},{N(move.Y)}")} (margin {N(m.Left)},{N(m.Top)},{N(m.Right)},{N(m.Bottom)}), "
                   + $"size {N(window.ActualWidth)}x{N(window.ActualHeight)} (wants {N(wants.Width)}x{N(wants.Height)}, "
                   + $"view {(view == null ? "none" : $"{N(view.ActualWidth)}x{N(view.ActualHeight)}")}, at most {N(window.MaxWidth)}x{N(window.MaxHeight)}), "
                   + $"host {N(hostWidth)}x{N(hostHeight)}, panel {room}, drawn at {(corner is Point c ? $"{N(c.X)},{N(c.Y)}" : "unknown")} of the host ({screen} on screen), "
                   + $"Visibility {window.Visibility}, shown {window.IsVisible}, loaded {window.IsLoaded}, hosted {hosted}, in the visual tree {parent != null}{parts}, "
                   + $"interface scale {scale.ToString("0.##", CultureInfo.InvariantCulture)}";
        }

        private static string N(double value) =>
            double.IsNaN(value) ? "NaN" : double.IsInfinity(value) ? "any" : value.ToString("0.#", CultureInfo.InvariantCulture);
    }
}
