using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;
using DynamicCampaignMod.Game.Mirror;
using Noesis;
using SeapowerUI.ViewModels;
using MapBase = MapControl.MapBase;

namespace DynamicCampaignMod.UI.Map
{
    // (0.25.1 TEST G5: zoomed far out, unit and port names fade out, for a clean global view) The base names (BaseLayer's
    // labels) and the groups' names (the game's group template on the map: the TextBlock bound to GroupOfUnits.Name under the symbol)
    // faded by the zoom (Core/Data/MapLabelFade: whole from 24 px a degree, gone by 16); the groups' symbols stay, the bases' markers fade
    // after their names (BaseLayer.FadeMarkers). Only the fading is here: how the labels look is BaseLayer's and the game's template's.
    // Cheap to drag: each frame only the map's scale is read; the labels are set only when the faded step changes (a zoom), and the
    // groups' names are looked for in the map's visual tree only then, or shortly after a group is put on the map while they are faded
    // (MapMirror.GroupsAdded: its symbol is drawn a frame or two later), never while the map merely pans.
    internal sealed class LabelFade
    {
        private const double MetresPerDegree = 111319.49079327358;
        // After a group is added while faded: looked for again this long after (its symbol drawn by then), once more later to be sure.
        private static readonly float[] AddedDelays = { 0.4f, 1.5f };

        private readonly BaseLayer _bases;
        private readonly MapMirror _mirror;
        private readonly List<TextBlock> _groupNames = new List<TextBlock>();
        private double _scale = double.NaN, _opacity = 1;
        private int _added = -1;
        private readonly List<float> _lookAt = new List<float>();

        public LabelFade(BaseLayer bases, MapMirror mirror)
        {
            _bases = bases;
            _mirror = mirror;
        }

        public void Frame(MapBase map)
        {
            if (map == null)
                return;
            double scale = map.ViewTransform.MapToViewMatrix.M11;
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (_mirror.GroupsAdded != _added)
            {
                _added = _mirror.GroupsAdded;
                if (_opacity < 1)
                {
                    foreach (float delay in AddedDelays)
                        _lookAt.Add(now + delay);
                    // (Kept in order, the earliest first: groups added a moment apart.)
                    _lookAt.Sort();
                }
            }
            bool look = false;
            if (_lookAt.Count > 0 && now >= _lookAt[0])
            {
                _lookAt.RemoveAt(0);
                look = true;
            }
            if (scale == _scale && !look)
                return;
            _scale = scale;
            // The markers themselves too, on their own ramps.
            _bases.FadeMarkers(System.Math.Abs(scale) * MetresPerDegree);
            double opacity = MapLabelFade.Opacity(scale * MetresPerDegree);
            if (opacity == _opacity && !look)
                return;
            bool wasWhole = _opacity >= 1;
            _opacity = opacity;
            foreach (UIElement label in _bases.Labels)
                Set(label, opacity, collapse: true);
            // (Everything but the markers fades, the holds' countdowns too.)
            foreach (UIElement badge in _bases.Badges)
                Set(badge, opacity, collapse: false);
            // (Faded from whole: the groups' names looked for afresh; whole again: set back on those found.)
            if (look || wasWhole && opacity < 1)
            {
                FindGroupNames(map);
                // ((Globe map, package 4: LabelFade finding the group names on the globe) None found where the game's
                // template takes clicks: looked for once more through everything (WalkHidden), and the log says which found them.)
                bool deep = _groupNames.Count == 0 && WalkHidden;
                if (deep)
                    FindGroupNames(map, all: true);
                if (_logs++ < 5)
                    Plugin.Log.LogInfo($"Label fade: {_groupNames.Count} group names{(deep ? " (by the walk through everything)" : "")}, {_bases.Labels.Count()} bases "
                                       + $"at {scale * MetresPerDegree:0.0} px a degree (the datums' callouts fade in DatumLayer).");
            }
            foreach (TextBlock name in _groupNames)
                Set(name, opacity, collapse: false);
            if (opacity >= 1)
            {
                _groupNames.Clear();
                _lookAt.Clear();
            }
        }

        // A base's name (the panel of its one or two lines, BaseLayer.Labels) taken out of the layout when gone (its marker stays where it is: the name is beside it, the panel aligned on the
        // symbol's side); a group's (the selected one's too) only made clear (the game's template is not ours to lay out again), a
        // countdown too (whether it shows is BaseLayer's).
        private static void Set(UIElement label, double opacity, bool collapse)
        {
            if (label == null)
                return;
            if (label.Opacity != (float)opacity)
                label.Opacity = (float)opacity;
            Visibility shown = collapse && opacity <= 0 ? Visibility.Collapsed : Visibility.Visible;
            if (collapse && label.Visibility != shown)
                label.Visibility = shown;
        }

        // The groups' names in the map's tree: a TextBlock whose DataContext is a group and whose text is its name. Not into what takes
        // no clicks (our names layer's thousands of letters, the weather, the game's labels): a group's name is a leaf under its symbol.
        // ((Globe map, package 4) `all`: through what takes no clicks too (WalkHidden off: never).)
        internal const bool WalkHidden = true;
        private int _logs;

        private void FindGroupNames(MapBase map, bool all = false)
        {
            _groupNames.Clear();
            var stack = new Stack<DependencyObject>();
            stack.Push(map);
            while (stack.Count > 0)
            {
                DependencyObject at = stack.Pop();
                if (at is TextBlock text)
                {
                    if (text.DataContext is GroupOfUnits group && text.Text == group.Name)
                        _groupNames.Add(text);
                    continue;
                }
                if (!all && at is UIElement element && !element.IsHitTestVisible)
                    continue;
                int count = VisualTreeHelper.GetChildrenCount(at);
                for (int i = 0; i < count; i++)
                    if (VisualTreeHelper.GetChild(at, i) is DependencyObject child)
                        stack.Push(child);
            }
        }
    }
}
