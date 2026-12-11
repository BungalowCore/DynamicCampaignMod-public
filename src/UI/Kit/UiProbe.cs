using System;
using System.Linq;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // ((Rework M1g: a probe, with the developer tools only (a Debug build)) Two facts the vanilla++ pass needs and only the running game can tell, logged once per place:
    // whether the game's theme resolves from one of our screens (its brushes and styles, "Brush.Foreground.Highlight" and others, found from
    // the element), and which of the game's XAML views are loaded at that moment (their asset uris), so that we know which of its screens and
    // templates can be reused there. Nothing visible; each place logs once a session.)
    internal static class UiProbe
    {
        private static readonly System.Collections.Generic.HashSet<string> Done = new System.Collections.Generic.HashSet<string>();
        private static readonly string[] Keys =
        {
            "Brush.Foreground.Highlight", "Brush.Foreground", "Brush.Background", "SimpleToggleButton", "MenuButton", "TextBlockLabel",
        };

        public static void Log(string where, FrameworkElement element)
        {
            if (!BuildInfo.DevTools || !Done.Add(where))
                return;
            try
            {
                string theme = element == null ? "no element"
                    : string.Join(", ", Keys.Select(k => $"{k} {(Found(element, k) ? "yes" : "no")}"));
                string[] uris = UnityEngine.Resources.FindObjectsOfTypeAll<NoesisXaml>()
                    .Select(UriOf).Where(u => !string.IsNullOrEmpty(u)).Distinct().OrderBy(u => u).ToArray();
                Plugin.Log.LogInfo($"UI probe ({where}): theme from our screen: {theme}. Game XAML loaded ({uris.Length}): {string.Join("; ", uris)}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"UI probe ({where}) failed: {e.GetBaseException().Message}");
            }
        }

        private static bool Found(FrameworkElement element, string key)
        {
            try
            {
                return element.TryFindResource(key) != null;
            }
            catch
            {
                return false;
            }
        }

        // A NoesisXaml asset's uri (its field or property "uri", by reflection: the name differs between Noesis versions); else its name.
        private static string UriOf(NoesisXaml xaml)
        {
            try
            {
                const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                object value = xaml.GetType().GetField("uri", all)?.GetValue(xaml) ?? xaml.GetType().GetProperty("uri", all)?.GetValue(xaml);
                return value as string ?? xaml.name;
            }
            catch
            {
                return xaml.name;
            }
        }
    }
}
