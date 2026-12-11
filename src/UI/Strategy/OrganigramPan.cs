using System;
using Noesis;

namespace DynamicCampaignMod.UI.Strategy
{
    // ((Rework F5; reworked: no zoom, no pan)
    // The Admiralty organigram's mouse. The chart is drawn at 100 % on its canvas (AdmiraltyWindow.xaml's OrgViewport, inside the chart's own
    // scroll: a tall chart scrolls with the wheel, as any column), its content (OrgContent, its size the layout's) at the canvas's corner, so a
    // point on the content is a point of Core/Sim/Organigram's layout. A press on a task force's line, moved past a few pixels, drags it (the
    // ghost OrgGhost beside the mouse, every card that could take it outlined, the one under the mouse in orange and named in the ghost:
    // AdmiraltyViewModel.OrgDragOver) and drops it (OrgDrop: AssignToSector, or why not); a press and release without moving is a click
    // (OrgClick: the card or line selected). The right button, or letting go over empty space, cancels a drag. The view's width, told to the
    // view model (OrgViewWidth), which fits its columns to it: its scroll's, less the scroll bar's gutter whether the bar shows or not. Detach
    // lets go of the view model.
    internal sealed class OrganigramPan
    {
        private const double DragPx = 4, ScrollBarWidth = 12;

        private readonly Canvas _viewport;
        private readonly FrameworkElement _content, _ghost, _scroll;
        private readonly AdmiraltyViewModel _model;
        private bool _down, _moved;
        private Point _from;
        private int _dragging;

        public OrganigramPan(Canvas viewport, FrameworkElement content, FrameworkElement ghost, FrameworkElement scroll, AdmiraltyViewModel model)
        {
            _viewport = viewport;
            _content = content;
            _ghost = ghost;
            _scroll = scroll;
            _model = model;
            _viewport.MouseLeftButtonDown += OnDown;
            _viewport.MouseMove += OnMove;
            _viewport.MouseLeftButtonUp += OnUp;
            _viewport.MouseRightButtonDown += OnRight;
            _viewport.LostMouseCapture += OnLost;
            _scroll.SizeChanged += OnSize;
            if (_scroll.ActualWidth > 0)
                _model.OrgViewWidth(ViewWidth);
        }

        // (Not the canvas's width: the bar coming and going changes that, and with it a chart drawn smaller to fit
        // (OrgScale), its height, and the bar again, for ever. StripStyles' ColumnScroll: the bar 12 wide.)
        private double ViewWidth => _scroll.ActualWidth - ScrollBarWidth;

        // The campaign screen taken down: every handler let go.
        public void Detach()
        {
            // (The window closed in mid-drag: its marks off the cards.)
            if (_dragging != 0)
                End();
            _viewport.MouseLeftButtonDown -= OnDown;
            _viewport.MouseMove -= OnMove;
            _viewport.MouseLeftButtonUp -= OnUp;
            _viewport.MouseRightButtonDown -= OnRight;
            _viewport.LostMouseCapture -= OnLost;
            _scroll.SizeChanged -= OnSize;
        }

        // (The columns fitted to the view's width, when it changes: the window shown at another size or scale.)
        private void OnSize(object sender, SizeChangedEventArgs args) => _model.OrgViewWidth(ViewWidth);

        private void OnLost(object sender, MouseEventArgs args) => End();

        private void OnDown(object sender, MouseButtonEventArgs args)
        {
            Point p = args.GetPosition(_content);
            _down = _viewport.CaptureMouse();
            _moved = false;
            _from = p;
            _dragging = _model.OrgDragFrom(p.X, p.Y);
            args.Handled = true;
        }

        private void OnMove(object sender, MouseEventArgs args)
        {
            if (!_down)
                return;
            Point p = args.GetPosition(_content);
            if (!_moved && Math.Abs(p.X - _from.X) + Math.Abs(p.Y - _from.Y) < DragPx)
                return;
            // (Moved with nothing to drag: not a click either, whatever it is let go over.)
            _moved = true;
            if (_dragging == 0)
                return;
            args.Handled = true;
            // (The ghost on the canvas, the point on the content: the same unless the chart is drawn smaller to fit, AdmiraltyViewModel.OrgScale.)
            Point on = args.GetPosition(_viewport);
            _ghost.Visibility = Visibility.Visible;
            // (To the mouse's left near the canvas's right edge: its text says where the task force goes, none of it cut.)
            Canvas.SetLeft(_ghost, on.X + 14 + _ghost.ActualWidth > _viewport.ActualWidth ? Math.Max(0, on.X - 14 - _ghost.ActualWidth) : on.X + 14);
            Canvas.SetTop(_ghost, on.Y + 8);
            _model.OrgDragOver(_dragging, p.X, p.Y);
        }

        private void OnUp(object sender, MouseButtonEventArgs args)
        {
            if (!_down)
                return;
            Point p = args.GetPosition(_content);
            bool moved = _moved;
            int dragging = _dragging;
            End();
            _viewport.ReleaseMouseCapture();
            args.Handled = true;
            if (!moved)
                _model.OrgClick(p.X, p.Y);
            else if (dragging != 0)
                _model.OrgDrop(dragging, p.X, p.Y);
        }

        // ((F5a) The right button cancels a drag (nothing assigned).)
        private void OnRight(object sender, MouseButtonEventArgs args)
        {
            if (!_down)
                return;
            End();
            _viewport.ReleaseMouseCapture();
            args.Handled = true;
        }

        private void End()
        {
            _down = false;
            if (_dragging != 0)
                _model.OrgDragOver(0, 0, 0);
            _dragging = 0;
            _moved = false;
            _ghost.Visibility = Visibility.Collapsed;
        }
    }
}
