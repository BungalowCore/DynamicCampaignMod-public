using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.UI.Kit;
using Noesis;
using SeaPower;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;
using MapPolyline = MapControl.MapPolyline;

namespace DynamicCampaignMod.UI.Map
{
    // ((Rework G9-6: the map shows it following) One dashed green line from the group his superior sent to the group it follows.
    // It exists only while a group is following him (CommandTree.Help); moved only when an end has moved by RoundsPerDegree's step (CampaignUI's throttled tick, as OtherCommandsLayer), never per frame.)
    internal sealed class GroupHelpLine
    {
        private static readonly Brush Green = new SolidColorBrush(Color.FromArgb(255, 0x7F, 0xCB, 0x8A));
        // (Dashes in stroke widths: 6 on, 5 off at 1.8.)
        private const string Dashes = "3.3,2.8";
        private const double RoundsPerDegree = 20;

        private readonly CampaignSim _sim;
        private readonly ViewSignature _signature = new ViewSignature();
        private Grid _root;
        private Canvas _lines;
        private MapPanel _panel;
        private MapPolyline _line;

        public GroupHelpLine(CampaignSim sim) => _sim = sim;

        public bool Hidden { get; set; }

        public void Attach()
        {
            _root = new Grid { IsHitTestVisible = false };
            _lines = new Canvas { IsHitTestVisible = false };
            _panel = MapBinding.Bind(new MapPanel { IsHitTestVisible = false });
            _root.Children.Add(_lines);
            _root.Children.Add(_panel);
            Singleton<CampaignViewModel>.Instance.Map.Map.ForegroundElements.Add(_root);
            _signature.Reset();
        }

        public void Detach()
        {
            if (_root != null && Singleton<CampaignViewModel>.InstanceExists())
                Singleton<CampaignViewModel>.Instance.Map?.Map?.ForegroundElements.Remove(_root);
            _root = null;
            _line = null;
        }

        public void Refresh()
        {
            if (_root == null)
                return;
            (GeoPoint From, GeoPoint To)? ends = Hidden ? null : _sim.Admiralty.HelpLine();
            ViewSignature signature = _signature.Begin().Add(ends.HasValue);
            if (ends is (GeoPoint From, GeoPoint To) line)
                signature.Add(line.From.Lat, RoundsPerDegree).Add(line.From.Lon, RoundsPerDegree).Add(line.To.Lat, RoundsPerDegree).Add(line.To.Lon, RoundsPerDegree);
            MapBase map = _panel.ParentMap;
            if (map == null || !signature.Changed())
                return;
            if (!ends.HasValue)
            {
                _lines.Children.Clear();
                _line = null;
                return;
            }
            if (_line == null)
            {
                _line = MapBinding.Bind(new MapPolyline { Stroke = Green, StrokeThickness = 1.8f, StrokeDashArray = Dashes, IsHitTestVisible = false });
                _line.ParentMap = map;
                _lines.Children.Add(_line);
            }
            GeoPoint from = ends.Value.From;
            // ((Globe map, package 3) A new array, not a List: the game copies and projects a List again every frame, MapPath.MutatesInPlace.)
            _line.Locations = new[] { GameGeo.PositionAlong(from, from), GameGeo.PositionAlong(from, ends.Value.To) };
        }
    }
}
