using System.Collections.Generic;
using DynamicCampaignMod.Core.Sim;
using DynamicCampaignMod.Game.Session;
using Noesis;

namespace DynamicCampaignMod.UI.Map
{
    // (Rework M1f-3: Display's "map label size", Small / Normal / Large) The mod's names on the map drawn at the chosen size: the
    // bases' names (BaseLayer), the sectors' (SectorLayer), the land war's cities (FrontLayer) and ((Rework Q4.5) the callouts on their dark plates
    // (datums, salvos, satellites, contact rings, order areas, waypoints' times)), each given its size through Sized, which keeps it so that a change
    // in the Options resizes them at once (Apply). The groups' names (MapLabelLayer) and the sea and land names (NameLayer, letter by letter) read
    // Factor themselves. Forgotten with the campaign screen (Forget).
    internal static class MapLabels
    {
        private static readonly List<(TextBlock Label, float Size)> Labels = new List<(TextBlock, float)>();
        // (Labels added since the last pruning.)
        private static int _added;

        public static float Factor => (float)UiScaling.LabelFactor(ModOptions.Current.MapLabelSize);

        // `label` at `size` times the chosen factor, kept for a change.
        public static TextBlock Sized(TextBlock label, float size)
        {
            label.FontSize = size * Factor;
            // (A layer that draws its names again leaves the old ones behind: those off the map let go every PruneEvery labels added; the
            // label being made, not yet on the map, is added after.)
            if (++_added >= PruneEvery)
            {
                _added = 0;
                Labels.RemoveAll(l => l.Label.Parent == null);
            }
            Labels.Add((label, size));
            return label;
        }

        // The choice changed: every kept label at its new size.
        public static void Apply()
        {
            float factor = Factor;
            foreach (var (label, size) in Labels)
                label.FontSize = size * factor;
        }

        private const int PruneEvery = 500;

        public static void Forget()
        {
            Labels.Clear();
            _added = 0;
        }
    }
}
