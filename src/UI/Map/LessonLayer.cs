using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapEllipse = MapControl.MapEllipse;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // ((Tutorial lessons: one orange ring with a title marks a place
    // on the globe, drawn once when the lesson starts, not animated; orange brackets mark a base the same way) The lesson's marks (LessonMarks)
    // on the campaign globe, placed as the Admiralty's rings are (AdmiraltyLayer: a MapEllipse whose semi-axes are arcs on the globe, GlobeMap.
    // EastAxis, and a label at the ring's north edge, both in a MapPanel of the map's foreground): the ring 2 px orange with a faint orange fill,
    // its title on a dark chip with an orange edge, in orange bold, above it; the bases it names bracketed in orange on their own markers
    // (BaseLayer.Pointed). Made again only when the lesson changes (LessonMarks.Signature), and the globe woken then (GlobeIdle: a still globe
    // may sleep through it); hidden under the contact screen as the other layers. Nothing per frame.
    internal sealed class LessonLayer
    {
        private static readonly Color Orange = Color.FromArgb(255, 0xF0, 0xA0, 0x30);
        private static readonly Brush Edge = new SolidColorBrush(Orange), Tint = new SolidColorBrush(Color.FromArgb(26, 0xF0, 0xA0, 0x30)),
            Chip = new SolidColorBrush(Color.FromArgb(255, 0x1E, 0x1F, 0x22));

        private readonly BaseLayer _bases;
        private Grid _root;
        private MapPanel _panel;
        private int _signature = -1;

        public LessonLayer(BaseLayer bases) => _bases = bases;

        public bool Hidden { get; set; }

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_panel);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _panel = null;
            _signature = -1;
            _bases?.Point(null);
        }

        // At the UI's tick: one int compared; the marks made again only when the lesson changed.
        public void Refresh(CampaignState state)
        {
            if (_root == null)
                return;
            Visibility shown = Hidden ? Visibility.Collapsed : Visibility.Visible;
            if (_root.Visibility != shown)
                _root.Visibility = shown;
            int signature = LessonMarks.Signature(state);
            MapBase map = _panel.ParentMap;
            if (signature == _signature || map == null)
                return;
            _signature = signature;
            LessonMarks marks = LessonMarks.Of(state);
            _panel.Children.Clear();
            if (marks.Ring != null)
                Ring(map, new GeoPoint(marks.Ring.lat, marks.Ring.lon), marks.Ring.nm, marks.Ring.label);
            _bases?.Point(marks.Bases.Count > 0 ? marks.Bases : null);
            GlobeIdle.Wake(GlobeIdle.Shown);
        }

        // The ring: 2 px orange, the fill orange at a tenth; the title's chip above its north edge (dark, a 1 px orange edge, 11 bold orange).
        private void Ring(MapBase map, GeoPoint centre, double nm, string title)
        {
            var circle = new MapEllipse
            {
                Stroke = Edge, Fill = Tint, StrokeThickness = 2f, IsHitTestVisible = false,
                Center = GameGeo.Position(centre), SemiMajorAxis = (float)(nm / 60), SemiMinorAxis = GlobeMap.EastAxis(nm, centre.Lat),
            };
            MapBinding.Bind(circle);
            circle.ParentMap = map;
            _panel.Children.Add(circle);
            if (string.IsNullOrWhiteSpace(title))
                return;
            var chip = new Border
            {
                Background = Chip, BorderBrush = Edge, BorderThickness = new Thickness(1), Padding = new Thickness(8, 1, 8, 2),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
                // (A little clear of the ring's edge, 6 px.)
                Margin = new Thickness(0, 0, 0, 6),
                Child = MapLabels.Sized(new TextBlock { Text = title.ToUpperInvariant(), FontWeight = FontWeight.Bold, Foreground = Edge, CharacterSpacing = 30 }, 11),
            };
            MapPanel.SetLocation(chip, GameGeo.Location(GeoPoint.Offset(centre, 0, nm)));
            _panel.Children.Add(chip);
        }
    }
}
