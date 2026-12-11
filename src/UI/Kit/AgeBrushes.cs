using DynamicCampaignMod.Core.Intel;
using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // (Rework O3: the Intelligence panel's Seen column and the bottom bar use the same steps and colours) A contact's age step as a
    // brush (Core/Intel/ContactAge.Colour: fresh green, stale amber, old dull red), one kept brush a step, for the panel's Seen column
    // (UI/Strategy/IntelViewModel) and the bottom bar's "Seen" field (UI/BottomBar); the text beside it is ContactAge.SeenText.
    internal static class AgeBrushes
    {
        private static readonly SolidColorBrush[] Steps = { Of(AgeStep.Fresh), Of(AgeStep.Stale), Of(AgeStep.Old) };

        private static SolidColorBrush Of(AgeStep step)
        {
            uint argb = ContactAge.Colour(step);
            return new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        }

        public static SolidColorBrush For(AgeStep step) => Steps[(int)step];
    }
}
