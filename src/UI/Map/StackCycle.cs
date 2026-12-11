using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Core.State;
using DynamicCampaignMod.Game.Mirror;
using MapControl;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;

namespace DynamicCampaignMod.UI.Map
{
    // Units sharing a spot, a new group beside its home base, can only be reached through the top one: a left click
    // on the selected symbol, with others on it, selects the next of them, base included (Core/Sim/MapStack). A click with nothing selected, or
    // on a symbol alone, is the game's. Looked at only on a click.
    internal sealed class StackCycle
    {
        private readonly MapMirror _mirror;
        private readonly Func<MapBase> _map;
        private readonly Func<bool> _allowed;
        private CampaignView _view;
        private MouseButtonEventHandler _onDown;

        public StackCycle(MapMirror mirror, Func<MapBase> map, Func<bool> allowed)
        {
            _mirror = mirror;
            _map = map;
            _allowed = allowed;
        }

        public void Attach()
        {
            _view = CampaignView.Instance;
            _onDown = (sender, args) =>
            {
                try
                {
                    Click(args);
                }
                catch (Exception e)
                {
                    Plugin.Log.LogWarning($"Map stack: {e.Message}");
                }
            };
            _view.PreviewMouseLeftButtonDown += _onDown;
        }

        public void Detach()
        {
            if (_view != null && _onDown != null)
                _view.PreviewMouseLeftButtonDown -= _onDown;
            _view = null;
            _onDown = null;
        }

        private void Click(MouseButtonEventArgs args)
        {
            CampaignViewModel model = Singleton<CampaignViewModel>.Instance;
            MapBase map = _map();
            if (args.ClickCount > 1 || model.SelectedGroup == null || map == null || DrawingTools.InUse || !_allowed() || !OnMap(args.Source as DependencyObject, map))
                return;
            Point click = args.GetPosition(map);
            double centreLon = map.Center.Longitude;
            var items = new List<GroupOfUnits>();
            var spots = new List<(double X, double Y)>();
            int selected = -1;
            void Add(GroupOfUnits group)
            {
                // (The turn of the world nearest the map's centre: theatre longitudes run past 180, Hawaii's bases and groups.)
                double lon = centreLon + GeoPoint.Lon180(group.GroupLocation._longitude - centreLon);
                // ((Globe map, step 1: a total conversion, no more old map) A group on the far side of the globe is
                // not on the screen: never picked (its point would mirror onto the near side). Always visible on the flat map.)
                if (!map.MapProjection.IsLocationVisible(group.GroupLocation._latitude, lon))
                    return;
                Point view = map.LocationToView(new MapControl.Location(group.GroupLocation._latitude, lon));
                if (ReferenceEquals(group, model.SelectedGroup))
                    selected = items.Count;
                items.Add(group);
                spots.Add((view.X, view.Y));
            }
            foreach (KeyValuePair<Mover, GroupOfUnits> group in _mirror.Groups)
                Add(group.Value);
            foreach (CampaignCity city in Singleton<CampaignMain>.Instance.Cities)
                Add(city);
            int next = MapStack.Next(spots, selected, click.X, click.Y);
            if (next < 0)
                return;
            model.SelectedGroup = items[next];
            args.Handled = true;
        }

        // On the map itself or something on it, not on a window or a bar over it.
        private static bool OnMap(DependencyObject source, MapBase map)
        {
            for (DependencyObject at = source; at != null; at = VisualTreeHelper.GetParent(at))
            {
                if (ReferenceEquals(at, map))
                    return true;
                if (at is Window)
                    return false;
            }
            return false;
        }
    }
}
