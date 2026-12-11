using System;
using System.Linq;
using Noesis;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Kit
{
    // The game's drawing templates (the map's drawing layer, its rulers, rings, markers, areas and texts, and the tools'
    // drawings in progress) are in DrawingToolsView.xaml, which the battle map, the mission editor and the task force
    // campaign merge into their views; the campaign map's view doesn't (0.18: the drawing tools drew nothing there). Found
    // among the game's loaded XAML assets (NoesisXaml: its own, or a view's dependency) and merged into the campaign view.
    internal static class GameTemplates
    {
        private const string DrawingTools = "DrawingToolsView.xaml";

        public static void AddDrawingTo(FrameworkElement root)
        {
            try
            {
                if (root.TryFindResource(typeof(MapDrawingLayer)) != null)
                    return;
                NoesisXaml xaml = Find(DrawingTools);
                if (xaml == null)
                {
                    Plugin.Log.LogWarning($"Drawing tools: the game's {DrawingTools} isn't loaded; drawings won't show on the campaign map.");
                    return;
                }
                if (!(xaml.Load() is ResourceDictionary templates))
                {
                    Plugin.Log.LogWarning($"Drawing tools: {xaml.uri} isn't a resource dictionary.");
                    return;
                }
                root.Resources.MergedDictionaries.Add(templates);
                Plugin.Log.LogInfo($"Drawing tools: the game's drawing templates merged ({xaml.uri}, {templates.Count} resources; layer template {(root.TryFindResource(typeof(MapDrawingLayer)) != null ? "found" : "still missing")}).");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Drawing tools: merging the game's templates: {e}");
            }
        }

        // A loaded XAML asset by file name, or a loaded one's dependency of that name. ((Rework M1g-1) Also the reference's templates in the
        // menu: Kit/UnitReference.Host.)
        internal static NoesisXaml Find(string fileName)
        {
            NoesisXaml[] loaded = UnityEngine.Resources.FindObjectsOfTypeAll<NoesisXaml>();
            bool Named(string uri) => uri != null && uri.Replace('\\', '/').EndsWith("/" + fileName, StringComparison.OrdinalIgnoreCase);
            return loaded.FirstOrDefault(x => Named(x.uri))
                   ?? loaded.SelectMany(x => x.xamls ?? new NoesisXaml.Xaml[0]).Where(d => d.xaml != null && Named(d.xaml.uri)).Select(d => d.xaml).FirstOrDefault();
        }
    }
}
