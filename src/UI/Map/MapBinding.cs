using HarmonyLib;
using Noesis;
using MapBase = MapControl.MapBase;
using MapPanel = MapControl.MapPanel;

namespace DynamicCampaignMod.UI.Map
{
    // As the game's map templates do (mapControl:MapPanel.ParentMap="{Binding RelativeSource=FindAncestor
    // MapBase}"): a map element binds to the map it ends up in; elements inside a MapPanel don't get it by
    // themselves. The attached property is private in MapPanel.
    internal static class MapBinding
    {
        // Looked up when first needed, and null if the game no longer has it (0.22: a static initialiser that threw made
        // every later use of the class throw, and every overlay of the map with it; Game/GameFacts logs it missing).
        private static DependencyProperty _parentMap;
        private static bool _looked;

        public static DependencyProperty ParentMapProperty
        {
            get
            {
                if (!_looked)
                {
                    _looked = true;
                    _parentMap = AccessTools.Field(typeof(MapPanel), "ParentMapProperty")?.GetValue(null) as DependencyProperty;
                    if (_parentMap == null)
                        Plugin.Log.LogWarning("MapPanel.ParentMapProperty not found: the campaign map's overlays won't follow the map.");
                }
                return _parentMap;
            }
        }

        public static T Bind<T>(T element) where T : FrameworkElement
        {
            if (ParentMapProperty != null)
                element.SetBinding(ParentMapProperty, new Binding { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(MapBase), 0) });
            return element;
        }
    }
}
