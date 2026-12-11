using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Command;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using Color = Noesis.Color;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // ((Rework F5: map markers on every unit, fading far out, a map-filter toggle) A marker by each of
    // the player's task forces and bases (Core/Sim/CommandMarkers: which, where, what it flies). Kept by key: an element made once per unit, its
    // place and look set only when they change; the panel's opacity by the zoom. Options' "Commander markers" (on by default) shows or hides it;
    // under the deployment scene, hidden. Refreshed a few times a second (the campaign screen's tick), not every frame: the map moves them itself.
    // ((Rework M1f-3) The chevron and its initials gave way to command flags: on a staff up
    // and to the left of the unit's symbol, the flag its commander's rank flies in his navy's pattern (Core/Sim/CommandFlags: the commissioning
    // pennant, the broad pennant, the star flags), none under direct control; in Career the units of the player's command ringed orange, his own
    // flag orange. Hovering a flag shows the commander's card (CommanderCard.xaml, made as the mouse comes onto it, never before); the ring and
    // the rest are never hit (IsHitTestVisible = false: clicks go to the units).
    // ((Rework Q4.5: the unit flags integrated with the names) No staff on the map: the flag small, at text height, inline before the
    // group's name (a child of the game's template, so it moves with the name: MapLabelLayer.SetFlag), and for a group in port or a base (no name in
    // the game) on its own beside the port's icon, in a row left of it (always there, never moved off). The ring stays where it was;
    // the hover too.)
    internal sealed class CommandMarkerLayer
    {
        private const double MetresPerDegree = 111319.49079327358;
        // (The orange ring round the symbol: a task force's, a base's.)
        private const double RingWidth = 30, RingHeight = 22, BaseRingWidth = 34, BaseRingHeight = 30;

        private static readonly SolidColorBrush FlagHalo = new SolidColorBrush(Color.FromArgb(255, MapLabelSet.HaloR, MapLabelSet.HaloG, MapLabelSet.HaloB)),
            RingBrush = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30)),
            HitBrush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
            TipBack = new SolidColorBrush(Color.FromArgb(245, 0x1B, 0x1F, 0x23)),
            TipEdge = new SolidColorBrush(Color.FromArgb(255, 0x4A, 0x52, 0x5B)),
            TipHead = new SolidColorBrush(Color.FromArgb(255, 0xF0, 0xA0, 0x30)),
            TipText = new SolidColorBrush(Color.FromArgb(255, 0xE8, 0xE8, 0xE8));
        private static readonly Dictionary<string, SolidColorBrush> Fills = new Dictionary<string, SolidColorBrush>();
        private static readonly Dictionary<string, Geometry> Shapes = new Dictionary<string, Geometry>();

        // The card's host for the hover (CommanderCard.xaml binds Card).
        public sealed class CardHost
        {
            public CommanderCardViewModel Card { get; internal set; }
        }

        private sealed class Drawn
        {
            public Canvas Root;
            public Rectangle Ring;
            // The flag and its hover, in a box of no size at the flag's corner: a child of the group's label, or of its row.
            public Canvas Box, Flag;
            public readonly TranslateTransform Move = new TranslateTransform();
            public Rectangle Hit;
            public double W, H;
            public float Factor;
            public bool Flies;
            public MapLabelLayer.GroupLabel Hosted;
            public string RowKey;
            public GeoPoint At;
            public string Look;
            public int NodeId;
            public bool Player;
            public string FlagName;
        }

        private readonly CampaignSim _sim;
        private readonly Dictionary<string, Drawn> _drawn = new Dictionary<string, Drawn>();
        private MapPanel _panel;
        private double _ppd = double.NaN;
        private bool _rowsChanged;

        // A port's flags, left of its icon: their box (MapLabelSet.FlagRow) and the transform that stands it there.
        private sealed class Row
        {
            public MapLabelPlacer.Label Label;
            public TranslateTransform Move;
            public Canvas Root;
            public readonly List<Drawn> Flags = new List<Drawn>();
        }

        private readonly Dictionary<string, Row> _rows = new Dictionary<string, Row>();

        // Set once the labels' layer is up.
        public MapLabelLayer Labels { get; set; }

        public CommandMarkerLayer(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }

        public void Attach()
        {
            // ((Rework M1f-3) The panel takes the mouse for the flags' hover; it has no background, so only a flag's own hit area is hit.)
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = true, Visibility = Visibility.Collapsed });
            MapViewModel map = Singleton<CampaignViewModel>.Instance.Map.Map;
            CampaignMapViewModel campaignMap = map.ForegroundElements.OfType<CampaignMapViewModel>().FirstOrDefault();
            // (Above the units: right after the campaign map's own layer.)
            int index = campaignMap != null ? map.ForegroundElements.IndexOf(campaignMap) + 1 : map.ForegroundElements.Count;
            map.ForegroundElements.Insert(Math.Min(map.ForegroundElements.Count, Math.Max(0, index)), _panel);
            _drawn.Clear();
            Warm();
        }

        // (The flags made and painted as the map comes up, under the load screen, while the panel is still collapsed:
        // made in the tick the zoom first shows them before, up to some 47 ms. Where each sits (a group's name, a port's row) stays the first
        // Refresh's, the labels not being up yet; the zoom still only shows or hides them.)
        private void Warm()
        {
            if (!Game.Session.ModOptions.Current.ShowCommandMarkers || _sim.State.Command == null)
                return;
            try
            {
                float factor = MapLabels.Factor;
                foreach (CommandMarkers.Marker marker in CommandMarkers.Of(_sim.State))
                {
                    if (_drawn.ContainsKey(marker.Key))
                        continue;
                    Drawn drawn = _drawn[marker.Key] = Make();
                    drawn.At = marker.At;
                    MapPanel.SetLocation(drawn.Root, GameGeo.Location(new GeoPoint(marker.At.Lat, GeoPoint.Lon180(marker.At.Lon))));
                    drawn.NodeId = marker.NodeId;
                    Paint(drawn, marker);
                    (drawn.Look, drawn.Factor) = (marker.Look + (marker.Base ? "|base" : "|tf"), factor);
                }
            }
            catch (Exception e)
            {
                // (Not warmed: Refresh makes what is missing, as before.)
                Plugin.Log.LogWarning($"Command flags warm-up: {e.Message}");
            }
        }

        public void Detach()
        {
            if (_panel != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_panel);
            _panel = null;
            _drawn.Clear();
            _rows.Clear();
            _ppd = double.NaN;
        }

        public void Refresh()
        {
            if (_panel == null)
                return;
            MapBase map = _panel.ParentMap;
            if (!Game.Session.ModOptions.Current.ShowCommandMarkers || Hidden || map == null || _sim.State.Command == null)
            {
                _panel.Visibility = Visibility.Collapsed;
                LetAllGo();
                return;
            }
            double ppd = Math.Abs(map.ViewTransform.MapToViewMatrix.M11) * MetresPerDegree;
            if (ppd != _ppd)
            {
                _ppd = ppd;
                _panel.Opacity = (float)CommandMarkers.Opacity(ppd);
                foreach (Drawn drawn in _drawn.Values)
                    if (drawn.Hosted != null)
                        FadeHosted(drawn);
            }
            if (_panel.Opacity <= 0)
            {
                _panel.Visibility = Visibility.Collapsed;
                return;
            }
            _panel.Visibility = Visibility.Visible;
            List<CommandMarkers.Marker> markers = CommandMarkers.Of(_sim.State);
            var seen = new HashSet<string>();
            foreach (CommandMarkers.Marker marker in markers)
            {
                seen.Add(marker.Key);
                if (!_drawn.TryGetValue(marker.Key, out Drawn drawn))
                    _drawn[marker.Key] = drawn = Make();
                if (drawn.At.Lat != marker.At.Lat || drawn.At.Lon != marker.At.Lon)
                {
                    drawn.At = marker.At;
                    MapPanel.SetLocation(drawn.Root, GameGeo.Location(new GeoPoint(marker.At.Lat, GeoPoint.Lon180(marker.At.Lon))));
                }
                drawn.NodeId = marker.NodeId;
                string look = marker.Look + (marker.Base ? "|base" : "|tf");
                float factor = MapLabels.Factor;
                if (drawn.Look != look || drawn.Factor != factor)
                {
                    (drawn.Look, drawn.Factor) = (look, factor);
                    Paint(drawn, marker);
                }
                Seat(drawn, marker);
            }
            foreach (string gone in _drawn.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                Off(_drawn[gone]);
                _panel.Children.Remove(_drawn[gone].Root);
                _drawn.Remove(gone);
            }
            if (_rowsChanged)
                LayRows();
        }

        // A marker's elements, empty: a canvas of no size centred on the unit (its ring round that point), and the flag's box with its hit area.
        private Drawn Make()
        {
            var root = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var ring = new Rectangle { Stroke = RingBrush, StrokeThickness = 2, RadiusX = 2, RadiusY = 2, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            var flag = new Canvas { IsHitTestVisible = false, RenderTransform = new ScaleTransform() };
            // ((M1f-3) The hover's area the flag alone: the unit's symbol under it keeps its clicks.)
            var hit = new Rectangle { Fill = HitBrush, IsHitTestVisible = true };
            root.Children.Add(ring);
            _panel.Children.Add(root);
            var drawn = new Drawn { Root = root, Ring = ring, Flag = flag, Hit = hit, At = new GeoPoint(double.NaN, double.NaN) };
            drawn.Box = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, RenderTransform = drawn.Move };
            drawn.Box.Children.Add(flag);
            drawn.Box.Children.Add(hit);
            // (Hovering shows the commander's card: made as the mouse comes onto the flag, never before.)
            hit.MouseEnter += (sender, args) => hit.ToolTip = Tip(drawn);
            return drawn;
        }

        // Its look: the ring, and the flag of its rank and navy at text height (MapLabelSet.FlagSize), a dark halo round it as the names'.
        private void Paint(Drawn drawn, CommandMarkers.Marker marker)
        {
            double ringW = marker.Base ? BaseRingWidth : RingWidth, ringH = marker.Base ? BaseRingHeight : RingHeight;
            drawn.Ring.Width = (float)ringW;
            drawn.Ring.Height = (float)ringH;
            Canvas.SetLeft(drawn.Ring, (float)(-ringW / 2));
            Canvas.SetTop(drawn.Ring, (float)(-ringH / 2));
            drawn.Ring.Visibility = marker.Ringed ? Visibility.Visible : Visibility.Collapsed;
            drawn.Player = marker.Player;
            drawn.FlagName = marker.Flag ? CommandFlags.Name(marker.Kind, marker.Stars) : null;
            drawn.Flies = marker.Flag;
            drawn.Hit.ToolTip = null;
            drawn.Flag.Children.Clear();
            if (!marker.Flag)
                return;
            var (w, h, scale, shift) = MapLabelSet.FlagSize(marker.Kind, MapLabelSet.GroupSize * MapLabels.Factor);
            (drawn.W, drawn.H) = (w, h);
            var transform = (ScaleTransform)drawn.Flag.RenderTransform;
            transform.ScaleX = transform.ScaleY = (float)scale;
            Canvas.SetTop(drawn.Flag, (float)-shift);
            drawn.Flag.Children.Add(new Path
            {
                Data = Shape(CommandFlags.Outline(marker.Kind)), Stroke = FlagHalo, StrokeThickness = (float)(2.6 / scale), StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false,
            });
            foreach (CommandFlags.Layer layer in CommandFlags.Draw(marker.Kind, marker.Stars, marker.Pattern, marker.Player))
                drawn.Flag.Children.Add(new Path { Data = Shape(layer.Data), Fill = Fill(layer.Fill), IsHitTestVisible = false });
            drawn.Hit.Width = (float)w;
            drawn.Hit.Height = (float)h;
            if (drawn.Hosted != null)
                Labels?.SetFlag(drawn.Hosted, drawn.Box, drawn.Move, w, h);
            if (drawn.RowKey != null)
                _rowsChanged = true;
        }

        // Where a flag goes: before its group's name when the group has a symbol on the map; else with the others of its port, or on its own.
        private void Seat(Drawn drawn, CommandMarkers.Marker marker)
        {
            MapLabelLayer.GroupLabel host = drawn.Flies && marker.PortId == null ? Labels?.LabelOf(marker.MoverId) : null;
            string row = !drawn.Flies || host != null ? null : MapLabelSet.RowBase(_sim.State, marker)?.id ?? marker.Key;
            if (host == drawn.Hosted && row == drawn.RowKey)
                return;
            Off(drawn);
            if (host != null)
            {
                drawn.Hosted = host;
                drawn.Box.HorizontalAlignment = HorizontalAlignment.Left;
                Labels.OverOf(host).Children.Add(drawn.Box);
                FadeHosted(drawn);
                Labels.SetFlag(host, drawn.Box, drawn.Move, drawn.W, drawn.H);
                return;
            }
            drawn.RowKey = row;
            drawn.Box.Opacity = 1;
            drawn.Box.Visibility = Visibility.Visible;
            if (row == null)
                return;
            if (!_rows.TryGetValue(row, out Row kept))
                _rows[row] = kept = NewRow(marker);
            kept.Flags.Add(drawn);
            kept.Root.Children.Add(drawn.Box);
            _rowsChanged = true;
        }

        // Off its group's name or its row.
        private void Off(Drawn drawn)
        {
            (drawn.Box.Parent as Panel)?.Children.Remove(drawn.Box);
            if (drawn.Hosted != null)
                Labels?.SetFlag(drawn.Hosted, null, null, 0, 0);
            drawn.Hosted = null;
            if (drawn.RowKey != null && _rows.TryGetValue(drawn.RowKey, out Row row))
            {
                row.Flags.Remove(drawn);
                _rowsChanged = true;
            }
            drawn.RowKey = null;
        }

        // A group's symbol gone: its flag off the name that was (the next refresh seats it again).
        public void LetGo(MapLabelLayer.GroupLabel label)
        {
            foreach (Drawn drawn in _drawn.Values)
                if (drawn.Hosted == label)
                {
                    (drawn.Box.Parent as Panel)?.Children.Remove(drawn.Box);
                    drawn.Hosted = null;
                }
        }

        private void LetAllGo()
        {
            foreach (Drawn drawn in _drawn.Values)
                if (drawn.Hosted != null)
                    Off(drawn);
        }

        // The panel's fade doesn't reach a flag in the game's template; gone, it takes no clicks.
        private void FadeHosted(Drawn drawn)
        {
            float opacity = (float)CommandMarkers.Opacity(_ppd);
            drawn.Box.Opacity = opacity;
            drawn.Box.Visibility = opacity > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private Row NewRow(CommandMarkers.Marker marker)
        {
            BaseDefinition b = MapLabelSet.RowBase(_sim.State, marker);
            var (w, h) = b != null ? MapLabelSet.BaseMarkerSize(b, _sim.State.Definition.ColocatedAirfield(b)) : (2 * MapLabelSet.GroupSymbolHalf, 2 * MapLabelSet.GroupSymbolHalf);
            double extra = b != null ? MapLabelSet.BaseBracket / 2 : 0;
            GeoPoint at = b != null ? new GeoPoint(b.lat, b.lon) : marker.At;
            var move = new TranslateTransform();
            var root = new Canvas { Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, RenderTransform = move };
            MapPanel.SetLocation(root, GameGeo.Location(at));
            _panel.Children.Add(root);
            return new Row { Root = root, Move = move, Label = MapLabelSet.FlagRow(w / 2 + extra, h / 2 + extra, 0, 0) };
        }

        // The rows as they stand: each flag in its cell, each row sized and stood left of its icon; an empty row taken off.
        private void LayRows()
        {
            _rowsChanged = false;
            var (cellW, _, _, _) = MapLabelSet.FlagSize(CommandFlags.Kind.Pennant, MapLabelSet.GroupSize * MapLabels.Factor);
            double cellH = MapLabelSet.FlagSize(CommandFlags.Kind.StarFlag, MapLabelSet.GroupSize * MapLabels.Factor).H;
            foreach (KeyValuePair<string, Row> entry in _rows.ToList())
            {
                Row row = entry.Value;
                if (row.Flags.Count == 0)
                {
                    _panel.Children.Remove(row.Root);
                    _rows.Remove(entry.Key);
                    continue;
                }
                for (int i = 0; i < row.Flags.Count; i++)
                {
                    Drawn drawn = row.Flags[i];
                    drawn.Move.X = (float)(i % MapLabelSet.FlagColumns * (cellW + MapLabelSet.FlagSpace));
                    drawn.Move.Y = (float)(i / MapLabelSet.FlagColumns * (cellH + MapLabelSet.FlagSpace) + (cellH - drawn.H) / 2);
                }
                (row.Label.W, row.Label.H) = MapLabelSet.RowSize(row.Flags.Count, cellW, cellH);
                MapLabelPlacer.AtHome(row.Label);
                (row.Move.X, row.Move.Y) = ((float)row.Label.Left, (float)row.Label.Top);
            }
        }

        // The hover: the commander's card (his portrait, rank, traits, record) under a line naming the flag; the player's own, his
        // title and post.
        private object Tip(Drawn drawn)
        {
            try
            {
                CampaignState state = _sim.State;
                var panel = new StackPanel { MaxWidth = 460 };
                var head = new TextBlock { FontSize = 11, Foreground = TipHead, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
                panel.Children.Add(head);
                CommandNode node = state.Command?.Node(drawn.NodeId);
                if (drawn.Player)
                {
                    head.Text = $"YOUR FLAG · {drawn.FlagName?.ToUpperInvariant()}";
                    panel.Children.Add(new TextBlock { Text = PlayerCommander.TitleAndTrait(state), FontSize = 15, Foreground = TipText });
                    if (state.Command?.PlayerNode is CommandNode post)
                        panel.Children.Add(new TextBlock { Text = Career.PostName(state, post), FontSize = 12, Foreground = TipText, Margin = new Thickness(0, 2, 0, 0) });
                }
                else
                {
                    head.Text = $"{drawn.FlagName?.ToUpperInvariant()} · {node?.Commander?.ToUpperInvariant()}";
                    var card = new CommanderCardViewModel(_sim, () => _sim.State.Command?.Node(drawn.NodeId));
                    card.Refresh();
                    FrameworkElement view = XamlLoader.Load("CommanderCard.xaml");
                    view.DataContext = new CardHost { Card = card };
                    panel.Children.Add(view);
                }
                return new Border { Background = TipBack, BorderBrush = TipEdge, BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 8), Child = panel };
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Command flag: its card not made ({e.Message}).");
                return drawn.FlagName;
            }
        }

        private static Geometry Shape(string data)
        {
            if (!Shapes.TryGetValue(data, out Geometry geometry))
                Shapes[data] = geometry = Geometry.Parse(data);
            return geometry;
        }

        private static SolidColorBrush Fill(string argb)
        {
            if (!Fills.TryGetValue(argb, out SolidColorBrush brush))
            {
                uint v = uint.Parse(argb.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                Fills[argb] = brush = new SolidColorBrush(Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v));
            }
            return brush;
        }
    }
}
