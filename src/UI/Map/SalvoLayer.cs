using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Intel;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using DynamicCampaignMod.UI.Kit;
using SeaPower;
using SeapowerUI.ViewModels;
using MapPanel = MapControl.MapPanel;
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Map
{
    // (0.23: the weapon visible on the map travelling to the target) Stand-off strikes' missiles in flight
    // (CampaignState.Salvos) on the campaign map, as the player's side knows them (Core/Intel/SalvoView): a small diamond each in its
    // side's colour, moving at the missiles' speed, a short label beside it ("48 × AGM-86C → Longtian AB 13:20Z") and a faint line
    // on to the base it flies at. The enemy's under the fog as its flights are: only once seen, where last seen and fading once lost,
    // the weapon once identified, without base, time or line. Hovering shows what it is; clicking the diamond or its label shows it
    // in the bottom bar (CampaignUI.ShowSalvo). Gone on arrival (the strike's report says what it did). Hidden while the deployment
    // scene is up (it draws its own).
    internal sealed class SalvoLayer
    {
        private const float MarkerSize = 9;
        private const string Diamond = "M 4,0 L 8,4 L 4,8 L 0,4 Z";

        private sealed class Shown
        {
            public Path Marker;
            public Border Label;
            public TextBlock Text;
            public MapPolyline Line;
            // ((Audit L12) Where the marker was last put, and the line's ends last given: a new place lays the panel out again,
            // new Locations remake the line (an end moved a pixel or more).)
            public GeoPoint? At, LineFrom, LineTo;
        }

        private readonly CampaignSim _sim;
        private readonly Action<Salvo> _open;
        private readonly Dictionary<Salvo, Shown> _shown = new Dictionary<Salvo, Shown>();
        private MapPanel _layer;
        private SolidColorBrush _friendly, _hostile, _friendlyLine, _hostileLine, _friendlyText, _hostileText;
        private static readonly SolidColorBrush Outline = new SolidColorBrush(Color.FromArgb(230, 15, 15, 15));
        private static readonly SolidColorBrush LabelBack = new SolidColorBrush(Color.FromArgb(170, 20, 20, 20));
        // (0.25, as the audit's F43 on convoy dots) The marker or label last pressed, and whether a map tool was in use then.
        private object _pressed;
        private bool _pressedInTool;

        // (The campaign map's pixels to a degree, the last frame's (Game/Mirror/MapMirror.PixelsPerDegree; 0 not known).)
        private readonly Func<double> _pixelsPerDegree;

        public SalvoLayer(CampaignSim sim, Action<Salvo> open, Func<double> pixelsPerDegree = null)
        {
            _sim = sim;
            _open = open;
            _pixelsPerDegree = pixelsPerDegree;
        }

        public bool Hidden { get; set; }

        public void Attach()
        {
            Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
            Color hostile = GameMapColors.Hostile.A > 0 ? GameMapColors.Hostile : Color.FromArgb(255, 255, 0, 0);
            _friendly = new SolidColorBrush(friendly);
            _hostile = new SolidColorBrush(hostile);
            _friendlyLine = new SolidColorBrush(Color.FromArgb(110, friendly.R, friendly.G, friendly.B));
            _hostileLine = new SolidColorBrush(Color.FromArgb(110, hostile.R, hostile.G, hostile.B));
            // (The side colour lightened, readable on the dark label, as the contact rings' labels: EngagementLayer.)
            _friendlyText = new SolidColorBrush(Lighten(friendly, 0.45f));
            _hostileText = new SolidColorBrush(Lighten(hostile, 0.45f));
            _layer = MapBinding.Bind(new MapPanel());
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_layer);
        }

        public void Detach()
        {
            if (_layer != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_layer);
            _layer = null;
            _shown.Clear();
        }

        // Every frame: the markers and their labels follow their salvos (the enemy's under the fog stay where last seen).
        public void Follow()
        {
            if (_layer == null)
                return;
            foreach (var entry in _shown)
                Place(entry.Value, SalvoView.ShownAt(_sim.State, entry.Key));
        }

        // A few times a second: salvos let go, seen and landed, their labels, lines on to their bases, fading, and what they tell on
        // hover.
        public void Refresh()
        {
            if (_layer == null)
                return;
            var views = new Dictionary<Salvo, SalvoView>();
            if (!Hidden)
                foreach (Salvo salvo in _sim.State.Salvos)
                    if (SalvoView.Of(_sim.State, _sim.Catalog, salvo) is SalvoView view)
                        views[salvo] = view;
            foreach (Salvo gone in _shown.Keys.Where(s => !views.ContainsKey(s)).ToList())
            {
                _layer.Children.Remove(_shown[gone].Line);
                _layer.Children.Remove(_shown[gone].Marker);
                _layer.Children.Remove(_shown[gone].Label);
                _shown.Remove(gone);
            }
            foreach (var entry in views)
            {
                SalvoView view = entry.Value;
                if (!_shown.TryGetValue(entry.Key, out Shown shown))
                    _shown[entry.Key] = shown = Create(entry.Key);
                if (shown.Line.ParentMap == null && _layer.ParentMap != null)
                    shown.Line.ParentMap = _layer.ParentMap;
                // (Counted on from the salvo, so the line doesn't jump a turn at the date line: GameGeo.PositionAlong.)
                shown.Line.Visibility = view.Target == null ? Visibility.Collapsed : Visibility.Visible;
                // (Made again only when an end moved a pixel or more at the map's scale (any move while the scale isn't
                // known): a salvo moves a little every refresh, mostly less than that zoomed out.)
                double ppd = _pixelsPerDegree?.Invoke() ?? 0;
                if (view.Target is GeoPoint target && !(Near(shown.LineFrom, view.Position, ppd) && Near(shown.LineTo, target, ppd)))
                {
                    (shown.LineFrom, shown.LineTo) = (view.Position, target);
                    // ((Globe map, package 3) A new array, not a List: the game copies and projects a List again every frame, MapPath.MutatesInPlace.)
                    shown.Line.Locations = new[] { GameGeo.PositionAlong(view.Position, view.Position), GameGeo.PositionAlong(view.Position, target) };
                }
                if (shown.Text.Text != view.Label)
                    shown.Text.Text = view.Label;
                // "Buff 1's missiles" and its fields, one a line ("Missiles 48 × AGM-86C", "Over it 13:20Z (1 h 6 min)"...).
                string tip = view.Title + "\n" + string.Join("\n", view.Fields.Select(f => f.Label == null ? f.Value : $"{f.Label} {f.Value}"));
                if (!Equals(shown.Marker.ToolTip, tip))
                    shown.Marker.ToolTip = shown.Label.ToolTip = tip;
                float opacity = (float)Math.Max(0.05, view.Visibility);
                shown.Marker.Opacity = shown.Label.Opacity = shown.Line.Opacity = opacity;
                Place(shown, view.Position);
            }
        }

        private Shown Create(Salvo salvo)
        {
            bool ours = _sim.State.IsPlayerSide(salvo.SideId);
            var shown = new Shown
            {
                Line = MapBinding.Bind(new MapPolyline { Stroke = ours ? _friendlyLine : _hostileLine, StrokeThickness = 1, IsHitTestVisible = false }),
                Marker = new Path
                {
                    Data = Geometry.Parse(Diamond),
                    Stretch = Stretch.Uniform,
                    Width = MarkerSize,
                    Height = MarkerSize,
                    Fill = ours ? _friendly : _hostile,
                    Stroke = Outline,
                    StrokeThickness = 1,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                Text = MapLabels.Sized(new TextBlock { Foreground = ours ? _friendlyText : _hostileText }, 12),
            };
            // (Beside the diamond, on its right.)
            shown.Label = new Border
            {
                Child = shown.Text,
                Background = LabelBack,
                Padding = new Thickness(3, 0, 3, 1),
                Margin = new Thickness(8, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
            };
            // (Clicked: the bottom bar shows it, as a group selected; the label too, the diamond being small.)
            foreach (FrameworkElement element in new FrameworkElement[] { shown.Marker, shown.Label })
            {
                element.MouseLeftButtonDown += (sender, args) =>
                {
                    _pressed = sender;
                    _pressedInTool = DrawingTools.InUse;
                };
                element.MouseLeftButtonUp += (sender, args) =>
                {
                    // (0.25, as the audit's F43 on convoy dots) A map tool in use (a drawing tool, a mission area being placed): the
                    // click is the tool's. Checked on the press too: a mission area placed on it ends its pick before the release.
                    bool tool = DrawingTools.InUse || ReferenceEquals(_pressed, sender) && _pressedInTool;
                    _pressed = null;
                    if (tool)
                        return;
                    try
                    {
                        _open(salvo);
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogError($"Showing {salvo.Name}'s missiles: {e}");
                    }
                    args.Handled = true;
                };
            }
            _layer.Children.Add(shown.Line);
            _layer.Children.Add(shown.Marker);
            _layer.Children.Add(shown.Label);
            return shown;
        }

        private static void Place(Shown shown, GeoPoint at)
        {
            if (Same(shown.At, at))
                return;
            shown.At = at;
            var location = GameGeo.Location(at);
            MapPanel.SetLocation(shown.Marker, location);
            MapPanel.SetLocation(shown.Label, location);
        }

        private static bool Same(GeoPoint? was, GeoPoint at) => was is GeoPoint w && w.Lat == at.Lat && w.Lon == at.Lon;

        // Less than a pixel from where it was at `ppd` pixels a degree (the campaign map equirectangular: as many either way); exactly there
        // while the scale isn't known.
        private static bool Near(GeoPoint? was, GeoPoint at, double ppd)
        {
            if (!(was is GeoPoint w))
                return false;
            double dLat = at.Lat - w.Lat, dLon = at.Lon - w.Lon;
            if (dLat == 0 && dLon == 0)
                return true;
            return ppd > 0 && (dLat * dLat + dLon * dLon) * ppd * ppd < 1;
        }

        private static Color Lighten(Color c, float share) => Color.FromArgb(c.A, (byte)(c.R + (255 - c.R) * share), (byte)(c.G + (255 - c.G) * share), (byte)(c.B + (255 - c.B) * share));
    }
}
