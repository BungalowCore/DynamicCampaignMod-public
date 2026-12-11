using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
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

namespace DynamicCampaignMod.UI.Map
{
    // (Rework O1: a selected unit's "horizon") While one of the player's groups, flights or bases is selected on the campaign map, a
    // light dotted ring round it: how far it holds a firm contact (Core/Intel/Detection.HorizonNm: its firm band against the reference warship,
    // a flight without a surface radar against the 100 m² air reference, cut by the weather where it is; a base its flat 100 nm). In the
    // friendly colour, faint, the datum line's small dots (DatumLayer); under the labels. Follows the unit; gone on deselect; hidden under the
    // deployment scene. Shown with the fog on or off. (Follow: when the radius is worked out again and the ring redrawn.)
    internal sealed class HorizonLayer
    {
        private const int Points = 72;
        private readonly CampaignSim _sim;
        private readonly MapMirror _mirror;
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;
        private BakedLine _ring;
        private object _selection;
        private double _nm;
        private GeoPoint _centre;

        public HorizonLayer(CampaignSim sim, MapMirror mirror)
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
            _root = null;
            _lines = null;
            _ring = null;
            _selection = null;
        }

        // Every frame: the selection now (CampaignViewModel.SelectedGroup). The radius worked out again at most once a real
        // second (which also catches a new weather cell where the unit is), or at once for a new selection or once the deployment scene is gone
        // (nothing is tracked while hidden); the ring's points made again only when the radius changed by RedrawNm or the unit moved MoveNm.
        private const double RedrawNm = 0.5, MoveNm = 0.2, RecomputeSeconds = 1;
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private double _drawnNm;

        public void Follow(object selection)
        {
            if (_lines == null)
                return;
            if (Hidden)
            {
                if (_ring != null)
                    _ring.Visibility = Visibility.Collapsed;
                _selection = null;
                return;
            }
            bool fresh = !ReferenceEquals(selection, _selection);
            bool recompute = fresh || _clock.Elapsed.TotalSeconds >= RecomputeSeconds;
            if (recompute)
                _clock.Restart();
            GeoPoint? at = Placed(selection, recompute);
            _selection = selection;
            if (at == null || _nm <= 0 || _panel.ParentMap == null)
            {
                if (_ring != null)
                    _ring.Visibility = Visibility.Collapsed;
                return;
            }
            bool redraw = fresh;
            if (_ring == null || _ring.ParentMap == null)
            {
                Color friendly = GameMapColors.Friendly.A > 0 ? GameMapColors.Friendly : Color.FromArgb(255, 0, 0, 255);
                GlobeLines.LetGo(_lines);
                _lines.Children.Clear();
                // ((Globe map, package 3) On the globe the game's own line, in a group of its own (GlobeLines' "horizon": rendered again
                // when it moves, alone).)
                _ring = MapBinding.Bind(new BakedLine { Stroke = new SolidColorBrush(Color.FromArgb(120, friendly.R, friendly.G, friendly.B)), StrokeThickness = 1f, StrokeDashArray = "1,3", IsHitTestVisible = false, GlobeGroup = GlobeLines.Horizon });
                _ring.ParentMap = _panel.ParentMap;
                _lines.Children.Add(_ring);
                redraw = true;
            }
            _ring.Visibility = Visibility.Visible;
            if (!redraw && Math.Abs(_nm - _drawnNm) <= RedrawNm && GeoPoint.DistanceNm(at.Value, _centre) <= MoveNm)
                return;
            _centre = at.Value;
            _drawnNm = _nm;
            _ring.Locations = Enumerable.Range(0, Points + 1).Select(i => GameGeo.PositionAlong(_centre, GeoPoint.Offset(_centre, i * 360.0 / Points, _nm))).ToList();
        }

        // Where the selected unit of ours is (a group at sea or a flight, else a base of ours), its radius worked out again when `changed`; null
        // for nothing of ours selected. ((Perf: the campaign map must never chug) Asked every frame: nothing allocated, the
        // mover checked by CampaignState.Mover's plain loops, a city's base found by a plain loop, not a LINQ closure each frame.)
        private GeoPoint? Placed(object selection, bool changed)
        {
            string player = _sim.State.PlayerSideId;
            if (_mirror.MoverOf(selection) is Mover mover)
            {
                if (mover.SideId != player || !ReferenceEquals(_sim.State.Mover(mover.Id), mover))
                    return null;
                if (changed)
                    _nm = _sim.Detection.HorizonNm(mover);
                return mover.Position;
            }
            if (selection is CampaignCity city && BaseNamed(city.Name) is BaseDefinition b2 && _sim.State.OwnerOf(b2.id) == player)
            {
                _nm = Detection.BaseHorizonNm;
                return _sim.State.Position(b2);
            }
            return null;
        }

        // The first base of that name (as FirstOrDefault did), or null.
        private BaseDefinition BaseNamed(string name)
        {
            foreach (BaseDefinition b in _sim.State.Definition.bases)
                if (b.name == name)
                    return b;
            return null;
        }
    }
}
