using Noesis;
using SeaPower;

namespace DynamicCampaignMod.UI.Kit
{
    // (Game 0.9) The game's tactical map colours, read from Settings_UI_Tactical.ini. Until 0.8.7 each was a property of UI_Parameters
    // (TM_FriendlyColor...); since 0.9 the game keeps them in one table by key (UI_Parameters.TryMapColor / TryMapValue, the "TM_" prefix
    // gone, the values the same). The Try forms on purpose: the plain MapColor / MapValue log an error for a key that is missing, and the
    // table is empty until the game has read its ini. A key that is missing gives a colour with no alpha (a thickness of 0), which every
    // caller already replaces with its own default.
    internal static class GameMapColors
    {
        public static Color Friendly => Of("FriendlyColor");
        public static Color Hostile => Of("HostileColor");
        public static Color SelectionBrackets => Of("SelectionBracketsColor");
        public static Color SelectionBracketsHover => Of("SelectionBracketsHoverColor");
        public static Color UnitOnMapRange => Of("UnitOnMapRangeColor");

        public static float UnitOnMapRangeThickness
        {
            get
            {
                try
                {
                    return UI_Parameters.TryMapValue("UnitOnMapRangeThickness", false, out float value) ? value : 0f;
                }
                catch (System.Exception)
                {
                    return 0f;
                }
            }
        }

        private static Color Of(string key)
        {
            try
            {
                return UI_Parameters.TryMapColor(key, false, out Color color) ? color : default;
            }
            catch (System.Exception)
            {
                return default;
            }
        }
    }
}
