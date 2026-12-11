using System;
using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Session;
using Noesis;
using SeaPower;

namespace DynamicCampaignMod.UI.Kit
{
    // (Rework M1f-3: one slider for all the mod's screens, 75-150 %, default following the game's own UI scale, applied live)
    // The mod's interface scale on its screens: each root the mod puts up (the top, strategy and bottom bars, the base screen, the contact's
    // scene, the fast-forward banner, every window's content, the start and setup screens) gets a LayoutTransform of the factor
    // (Core/Sim/UiScaling.Factor: the chosen percentage over the game's own UI scale), so it lays itself out in the room left at that size, as
    // a whole. One transform a root, kept by the root's key (a root put up again replaces its old one: no list growing); a change (the slider,
    // or the game's own UI scale moving: Tick) sets them all at once and tells Changed (the campaign screen moves what sits under the top bar).
    internal static class UiScale
    {
        private static readonly Dictionary<string, ScaleTransform> Transforms = new Dictionary<string, ScaleTransform>();
        private static double _factor = double.NaN;

        // Told after the factor changed (the bars and windows already scaled).
        public static event Action Changed;

        public static float GameScale => Singleton<OptionsManager>.InstanceExists() ? Singleton<OptionsManager>.Instance.UIScale : 1f;

        // The factor now, and the percentage the slider shows.
        public static double Factor => UiScaling.Factor(ModOptions.Current.UiScale, GameScale);
        public static int Percent => UiScaling.Percent(ModOptions.Current.UiScale, GameScale);
        public static bool Following => ModOptions.Current.UiScale <= 0;

        // `element` drawn at the mod's scale, as the root `key` (its old transform, if another root had the key, let go).
        public static void Apply(string key, FrameworkElement element)
        {
            if (element == null)
                return;
            double factor = Factor;
            var transform = new ScaleTransform((float)factor, (float)factor);
            Transforms[key] = transform;
            element.LayoutTransform = transform;
        }

        // A root taken down.
        public static void Forget(string key) => Transforms.Remove(key);

        // The slider moved: saved, and every root at the new size at once.
        public static void Set(int percent)
        {
            int clamped = UiScaling.Clamp(percent);
            if (ModOptions.Current.UiScale == clamped)
                return;
            ModOptions.Current.UiScale = clamped;
            ModOptions.Current.Save();
            Update();
        }

        // "Follow the game's scale" again.
        public static void Follow()
        {
            if (ModOptions.Current.UiScale == 0)
                return;
            ModOptions.Current.UiScale = 0;
            ModOptions.Current.Save();
            Update();
        }

        // (The campaign screen's tick, the menu's pages as they open) The game's own UI scale may have moved: the roots follow. Cheap when
        // nothing changed (one comparison).
        public static void Update()
        {
            double factor = Factor;
            if (factor == _factor)
                return;
            _factor = factor;
            foreach (ScaleTransform transform in Transforms.Values)
            {
                transform.ScaleX = (float)factor;
                transform.ScaleY = (float)factor;
            }
            try
            {
                // (The open windows' sizes with them.)
                WindowService.Rescaled();
                Changed?.Invoke();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"UI scale: {e.Message}");
            }
        }
    }
}
