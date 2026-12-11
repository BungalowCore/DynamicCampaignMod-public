using Noesis;

namespace DynamicCampaignMod.UI.Kit
{
    // (Rework F6b: a drawn 8 px Ellipse in the light's colour in place of the ● status light text) The control light of a unit
    // run by its commander or under direct control, drawn as an 8 px disc beside its text (the MISSION and DETAILS headers), in the colours of
    // the organigram's lights and the map's commander markers: filled navy blue when its commander runs it, a grey outline under
    // direct control.
    internal static class Lights
    {
        public static readonly Brush CommanderBlue = new SolidColorBrush(Color.FromArgb(255, 0x2E, 0x5C, 0xA8));
        public static readonly Brush DirectGrey = new SolidColorBrush(Color.FromArgb(255, 0x9A, 0xA0, 0xA6));
        public static readonly Brush None = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));

        public static (Brush Fill, Brush Stroke) Of(bool commanderRuns) => commanderRuns ? (CommanderBlue, CommanderBlue) : (None, DirectGrey);
    }
}
