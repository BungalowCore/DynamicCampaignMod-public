using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapEllipse = MapControl.MapEllipse;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // ((Rework G9-7) The other commands' operations on the campaign map, from the
    // fleet post up (Sim/AdmiraltyOthers): each phase's area in a dashed, hollow ring, the green of a delegated command, the fleet's pennant and name first on its plate.
    // Nothing per frame: made again only when an integer signature of the phases changes (CampaignUI's throttled tick, as AdmiraltyLayer). Under the mouse, a tip (as LaneLayer's: the
    // view's mouse-move, a few sums over the rings, the rings themselves take no clicks, so the units under them keep theirs); the tip's words are worked out as it opens on a ring.
    internal sealed class OtherCommandsLayer
    {
        private static readonly Color Green = Color.FromArgb(255, 0x7F, 0xCB, 0x8A);
        private static readonly Brush GreenRing = new SolidColorBrush(Color.FromArgb(242, 0x7F, 0xCB, 0x8A)), GreenInk = new SolidColorBrush(Green),
            Plate = new SolidColorBrush(Color.FromArgb(190, 0x10, 0x14, 0x18)), Ink = new SolidColorBrush(Color.FromArgb(255, 0xD7, 0xD7, 0xD7)), Grey = new SolidColorBrush(Color.FromArgb(255, 0x94, 0x9A, 0xA1)),
            TipBack = new SolidColorBrush(Color.FromArgb(255, 0x2B, 0x2D, 0x31)), TipEdge = new SolidColorBrush(Color.FromArgb(255, 0x3F, 0x41, 0x47));
        private static Geometry _pennant;
        // (How near the ring's line the mouse must be, in pixels.)
        private const double RingPx = 8;

        private sealed class Ring
        {
            public int OperationId;
            public GeoPoint Centre;
            public double Nm;
            public FrameworkElement Label;
        }

        private readonly CampaignSim _sim;
        private readonly ViewSignature _signature = new ViewSignature();
        private readonly List<Ring> _rings = new List<Ring>();
        private Grid _root;
        private MapPanel _panel, _hoverPanel;
        private Border _hover;
        private FrameworkElement _view;
        private MouseEventHandler _onMove;
        private int _tipFor;
        private int _hoverFailures;

        public OtherCommandsLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }
        public bool On { get; set; } = true;

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_panel);
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            map.ForegroundElements.Add(_root);
            _hover = new Border
            {
                Background = TipBack, BorderBrush = TipEdge, BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Width = 348,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(18, 16, 0, 0), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
            };
            _hoverPanel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _hoverPanel.Children.Add(_hover);
            map.ForegroundElements.Add(_hoverPanel);
            _view = CampaignView.Instance;
            _onMove = (sender, args) => Hover(args);
            _view.PreviewMouseMove += _onMove;
            _signature.Reset();
        }

        public void Detach()
        {
            if (_view != null && _onMove != null)
                _view.PreviewMouseMove -= _onMove;
            _view = null;
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists() && Singleton<CampaignViewModel>.Instance.Map?.Map is MapViewModel map)
            {
                map.ForegroundElements.Remove(_root);
                map.ForegroundElements.Remove(_hoverPanel);
            }
            _root = null;
            _hover = null;
            _rings.Clear();
        }

        public void Refresh()
        {
            if (_root == null)
                return;
            bool shown = On && !Hidden && _sim.Admiralty.SeesOtherOperations;
            _root.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            ViewSignature signature = _signature.Begin().Add(shown);
            if (shown && _sim.State.Command is CommandTree tree)
                for (int i = 0; i < tree.Held.Count; i++)
                {
                    HeldOperation held = tree.Held[i];
                    AdmiraltyOrder phase = held.Phase;
                    if (phase != null)
                        signature.Add(held.Operation.Id).Add(held.Current).Add((int)phase.Status).Add(phase.Area.Lat, 20).Add(phase.Area.Lon, 20).Add(phase.AreaNm, 1);
                }
            MapBase map = _panel.ParentMap;
            if (map == null || !signature.Changed())
                return;
            _panel.Children.Clear();
            _rings.Clear();
            HideTip();
            if (!shown)
                return;
            foreach (OtherOperation other in _sim.Admiralty.OtherOperations())
                if (other.Phase.AreaNm > 0)
                    Draw(map, other);
        }

        private void Draw(MapBase map, OtherOperation other)
        {
            GeoPoint centre = other.Phase.Area;
            double nm = other.Phase.AreaNm;
            var circle = new MapEllipse
            {
                Stroke = GreenRing, Fill = null, StrokeThickness = 2f, StrokeDashArray = "4,3", IsHitTestVisible = false,
                Center = GameGeo.Position(centre), SemiMajorAxis = (float)(nm / 60), SemiMinorAxis = GlobeMap.EastAxis(nm, centre.Lat),
            };
            MapBinding.Bind(circle);
            circle.ParentMap = map;
            _panel.Children.Add(circle);
            _pennant ??= Geometry.Parse("M0,0 L13,4.5 L0,9 Z");
            var head = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
            head.Children.Add(new Path { Data = _pennant, Fill = GreenInk, Width = 13, Height = 9, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(MapLabels.Sized(new TextBlock { Text = other.Plate, FontWeight = FontWeight.Medium, Foreground = GreenInk }, 12));
            var words = new StackPanel { IsHitTestVisible = false };
            words.Children.Add(head);
            words.Children.Add(MapLabels.Sized(new TextBlock { Text = other.PlateLine, Foreground = Ink, HorizontalAlignment = HorizontalAlignment.Center }, 12));
            var label = new Border
            {
                Background = Plate, CornerRadius = new CornerRadius(2), Padding = new Thickness(5, 1, 5, 2), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false, Child = words,
            };
            MapPanel.SetLocation(label, GameGeo.Location(GeoPoint.Offset(centre, 0, nm)));
            _panel.Children.Add(label);
            _rings.Add(new Ring { OperationId = other.Held.Operation.Id, Centre = centre, Nm = nm, Label = label });
        }

        private void HideTip()
        {
            _tipFor = 0;
            if (_hover != null)
                _hover.Visibility = Visibility.Collapsed;
        }

        // The ring or plate under the mouse, if the map itself is under it and nothing with a tip of its own.
        private void Hover(MouseEventArgs args)
        {
            try
            {
                if (_rings.Count == 0 || _root == null || _root.Visibility != Visibility.Visible)
                {
                    HideTip();
                    return;
                }
                MapBase map = _panel.ParentMap;
                if (map == null || !LaneLayer.OverMap(args.Source as DependencyObject, map, out bool tipped) || tipped)
                {
                    HideTip();
                    return;
                }
                Point at = args.GetPosition(map);
                Ring ring = Under(map, at);
                if (ring == null)
                {
                    HideTip();
                    return;
                }
                // (Beside the cursor, the other way near the map's right and bottom edges.)
                bool left = at.X > map.ActualWidth - 390, up = at.Y > map.ActualHeight - 190;
                _hover.HorizontalAlignment = left ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                _hover.VerticalAlignment = up ? VerticalAlignment.Bottom : VerticalAlignment.Top;
                _hover.Margin = new Thickness(left ? 0 : 18, up ? 0 : 16, left ? 14 : 0, up ? 12 : 0);
                // ((Globe map, package 4) On the disc here: Under found a ring through the Try form.)
                MapPanel.SetLocation(_hover, map.ViewToLocation(at));
                if (ring.OperationId != _tipFor)
                {
                    OtherOperation other = _sim.Admiralty.OtherOperations().Find(o => o.Held.Operation.Id == ring.OperationId);
                    if (other == null)
                    {
                        HideTip();
                        return;
                    }
                    _tipFor = ring.OperationId;
                    _hover.Child = Tip(other);
                }
                _hover.Visibility = Visibility.Visible;
            }
            catch (Exception e)
            {
                if (_hoverFailures++ < 3)
                    Plugin.Log.LogWarning($"Other commands' tip: {e.Message}");
            }
        }

        private Ring Under(MapBase map, Point at)
        {
            // ((Globe map, package 4) The Try forms: off the globe's disc no ring and no tip (ViewToLocation gave its centre there),
            // a plate on the far side never hovered (LocationToView mirrored it onto the near side).)
            if (!map.TryViewToGeoPosition(at, out GeoPosition here)
                || !map.TryViewToGeoPosition(new Point(at.X + (float)RingPx, at.Y), out GeoPosition beside) && !map.TryViewToGeoPosition(new Point(at.X - (float)RingPx, at.Y), out beside))
                return null;
            var p = new GeoPoint(here._latitude, _sim.State.Definition.bounds.Continuous(here._longitude));
            double tolerance = GeoPoint.DistanceNm(p, new GeoPoint(beside._latitude, _sim.State.Definition.bounds.Continuous(beside._longitude)));
            foreach (Ring ring in _rings)
            {
                if (Math.Abs(GeoPoint.DistanceNm(p, ring.Centre) - ring.Nm) <= tolerance)
                    return ring;
                // (Its plate stands centred above the top of the ring.)
                if (!map.TryLocationToView(GameGeo.Position(GeoPoint.Offset(ring.Centre, 0, ring.Nm)), out Point top))
                    continue;
                if (Math.Abs(at.X - top.X) <= ring.Label.ActualWidth / 2 && at.Y <= top.Y && at.Y >= top.Y - ring.Label.ActualHeight)
                    return ring;
            }
            return null;
        }

        // The tip: portrait, fleet, commander, operation; Phase, Now, Deadline.
        private UIElement Tip(OtherOperation other)
        {
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = other.Fleet, FontSize = 13, FontWeight = FontWeight.Bold, Foreground = Ink, TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text = other.Person != null ? $"{other.Who} · his own operation" : other.Who, FontSize = 11.5f, Foreground = Grey, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            words.Children.Add(new TextBlock { Text = $"{other.Code} · {other.Type}", FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Ink, Margin = new Thickness(0, 4, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string file = other.Person != null ? CommanderView.PortraitOf(_sim.State, other.Person) : null;
            if (file != null && UnitImages.Portrait(file) is ImageSource face)
                head.Children.Add(new Border { Width = 42, Height = 56, BorderBrush = TipEdge, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 10, 0), Child = new Image { Source = face, Stretch = Stretch.UniformToFill } });
            Grid.SetColumn(words, 1);
            head.Children.Add(words);
            var facts = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Fact(facts, "Phase", other.PhaseShort);
            Fact(facts, "Now", other.Doing);
            Fact(facts, "Deadline", other.DeadlineFull);
            var tip = new StackPanel();
            tip.Children.Add(head);
            tip.Children.Add(facts);
            return tip;
        }

        private static void Fact(Grid facts, string key, string value)
        {
            int row = facts.RowDefinitions.Count;
            facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = key, FontSize = 11, Foreground = Grey, Margin = new Thickness(0, 0, 0, 2) };
            var line = new TextBlock { Text = value, FontSize = 12, Foreground = Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) };
            Grid.SetRow(name, row);
            Grid.SetRow(line, row);
            Grid.SetColumn(line, 1);
            facts.Children.Add(name);
            facts.Children.Add(line);
        }
    }
}
