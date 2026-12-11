using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using MapPanel = MapControl.MapPanel;
using Squadron = DynamicCampaignMod.Core.State.Squadron;

namespace DynamicCampaignMod.UI.Map
{
    // ((1.0.4: a dashed line from the field or carrier to the target, while that field or carrier is selected) The
    // missions given to flights still on the ground (PendingFlight.Order, Missions.Ground), drawn while their field or their carrier's group is
    // selected on the campaign map, or its AIR OPS window is open for it: from the field or the carrier to the order's target (the mission's
    // point, a base, the group to cover, a lane's middle), thin, dashed and light, with a small ring at the target.
    // Static lines (BakedLine, the waypoint group on the globe): the list worked out again when the selection or the window changes and
    // at most once a real second (a new order, a carrier under way, a group to cover sailing); a line's points made again only when an end moved
    // MoveNm. Nothing allocated on the other frames; hidden under the deployment scene.
    internal sealed class OrderLineLayer
    {
        private const double MoveNm = 0.5, RingNm = 6, RecomputeSeconds = 1;
        private const int RingPoints = 24;
        private static readonly Color LineColor = Color.FromArgb(220, 232, 232, 232), RingColor = Color.FromArgb(230, 240, 160, 48);

        private readonly CampaignSim _sim;
        private readonly MapMirror _mirror;
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;
        private object _selection, _window;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        // One order drawn: its line, its ring and the ends they were drawn at.
        private sealed class Drawn
        {
            public BakedLine Line, Ring;
            public GeoPoint From, To;
        }

        private readonly Dictionary<int, Drawn> _drawn = new Dictionary<int, Drawn>();

        public OrderLineLayer(CampaignSim sim, MapMirror mirror)
        {
            _sim = sim;
            _mirror = mirror;
        }

        public bool Hidden { get; set; }

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            if (_lines != null)
                GlobeLines.LetGo(_lines);
            _root = null;
            _lines = null;
            _drawn.Clear();
            _selection = _window = null;
        }

        // Every frame: the map's selection (CampaignViewModel.SelectedGroup) and the AIR OPS window open (its field, or its carrier group; null:
        // none). Worked out again only for a new selection or window, or once RecomputeSeconds went by.
        public void Follow(object selection, object airOpsFor)
        {
            if (_lines == null)
                return;
            bool fresh = !ReferenceEquals(selection, _selection) || !ReferenceEquals(airOpsFor, _window);
            if (!fresh && _clock.Elapsed.TotalSeconds < RecomputeSeconds)
                return;
            _clock.Restart();
            _selection = selection;
            _window = airOpsFor;
            if (Hidden || _panel.ParentMap == null)
            {
                Clear();
                return;
            }
            BaseDefinition selectedField = selection is CampaignCity city ? FieldOf(_sim.State.Definition.bases.FirstOrDefault(b => b.name == city.Name)) : null;
            TaskForce selectedGroup = _mirror.MoverOf(selection) as TaskForce;
            BaseDefinition windowField = FieldOf(airOpsFor as BaseDefinition);
            TaskForce windowGroup = airOpsFor as TaskForce;
            var shown = new HashSet<int>();
            string player = _sim.State.PlayerSideId;
            foreach (PendingFlight pending in _sim.State.PendingFlights)
            {
                if (pending.Order == null)
                    continue;
                GeoPoint from;
                if (pending.CarrierHullId != 0)
                {
                    if (_sim.Deck.HullOf(pending.CarrierHullId, out TaskForce group) == null || group.SideId != player || group != selectedGroup && group != windowGroup)
                        continue;
                    from = group.Position;
                }
                else
                {
                    Squadron squadron = _sim.State.Squadron(pending.SquadronId);
                    if (squadron == null || squadron.SideId != player || squadron.BaseId != selectedField?.id && squadron.BaseId != windowField?.id)
                        continue;
                    from = _sim.State.Position(_sim.State.Base(squadron.BaseId));
                }
                GeoPoint to = pending.Order.Kind == MissionKind.Cover && _sim.State.TaskForces.FirstOrDefault(t => t.Id == pending.Order.TargetId) is TaskForce covered
                    ? covered.Position : pending.Order.Point;
                shown.Add(pending.Id);
                Draw(pending.Id, from, to);
            }
            foreach (int id in _drawn.Keys.Where(id => !shown.Contains(id)).ToList())
                Remove(id);
        }

        // The airfield of a base (a port's co-located field: the squadrons are based there), null for one without.
        private BaseDefinition FieldOf(BaseDefinition b) =>
            b == null ? null : b.kind == BaseKind.AirBase ? b : _sim.State.Definition.ColocatedAirfield(b);

        private void Draw(int id, GeoPoint from, GeoPoint to)
        {
            if (!_drawn.TryGetValue(id, out Drawn drawn))
            {
                drawn = new Drawn
                {
                    Line = Line(LineColor, "7,5"),
                    Ring = Line(RingColor, null),
                };
                _drawn[id] = drawn;
            }
            else if (GeoPoint.DistanceNm(drawn.From, from) < MoveNm && GeoPoint.DistanceNm(drawn.To, to) < MoveNm)
                return;
            drawn.From = from;
            drawn.To = to;
            drawn.Line.Locations = new[] { from, to }.Select(c => GameGeo.PositionAlong(from, c)).ToList();
            List<GeoPoint> ring = Enumerable.Range(0, RingPoints + 1).Select(i => GeoPoint.Offset(to, i * 360.0 / RingPoints, RingNm)).ToList();
            drawn.Ring.Locations = ring.Select(c => GameGeo.PositionAlong(to, c)).ToList();
        }

        private BakedLine Line(Color color, string dashes)
        {
            var line = MapBinding.Bind(new BakedLine { Stroke = new SolidColorBrush(color), StrokeThickness = 1.5f, IsHitTestVisible = false, GlobeGroup = GlobeLines.Waypoint, GlobeLayerOffset = 2 });
            if (dashes != null)
                line.StrokeDashArray = dashes;
            line.ParentMap = _panel.ParentMap;
            _lines.Children.Add(line);
            return line;
        }

        private void Remove(int id)
        {
            if (!_drawn.TryGetValue(id, out Drawn drawn))
                return;
            _lines.Children.Remove(drawn.Line);
            _lines.Children.Remove(drawn.Ring);
            _drawn.Remove(id);
        }

        private void Clear()
        {
            foreach (int id in _drawn.Keys.ToList())
                Remove(id);
        }
    }
}
