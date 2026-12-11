using System.Collections.Generic;
using Noesis;
using UnityEngine;

namespace DynamicCampaignMod.UI.Kit
{
    // The in-battle button icons (air ops, formation manager, message log, ...). The battle screen adds them
    // to its own resources from its sprite list at start; the campaign screen never gets them, so its own
    // message log toggle and ours showed empty. They are Unity Resources under ui/misc, so load them and add
    // them to the campaign screen's resources under the same keys (DynamicResource button_airops, ...).
    internal static class GameIcons
    {
        private static readonly string[] Names =
        {
            "button_airops", "button_formationmanager", "button_messagelog", "button_cameracontrols", "button_maximize_map",
        };

        public static void AddTo(FrameworkElement root)
        {
            var missing = new List<string>();
            foreach (string name in Names)
            {
                foreach (string key in new[] { name, name + "_lit" })
                {
                    if (root.Resources.Contains(key))
                        continue;
                    var texture = Resources.Load<Texture2D>("ui/misc/" + key);
                    if (texture == null)
                        missing.Add(key);
                    else
                        root.Resources[key] = new TextureSource(texture);
                }
            }
            if (missing.Count > 0)
                Plugin.Log.LogWarning($"Game icons not found: {string.Join(", ", missing)}.");
        }
    }
}
