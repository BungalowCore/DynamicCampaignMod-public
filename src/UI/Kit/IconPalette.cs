using System;
using Noesis;
using SeaPower;
using SeapowerUI;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Kit
{
    // (Game 0.9) The colours of the game's unit symbols in the mod's own views.
    //
    // The game's UnitIcons style (CommonMap.xaml) drew a symbol in its data's UnitColorBrush until 0.8.7. Since 0.9 it is forty lines: the
    // symbol's stroke comes from a converter (SeapowerUI.UnitPostureBrushConverter) that takes the data's UnitPalette (friendly, enemy,
    // neutral...) and looks it up in a table of brushes, the resource "UnitPostureColors", which only the game's maps have (its
    // MapPaletteSwapper puts the day or the night table on a MapBase). UnitColorBrush is no longer read. A symbol whose data has no
    // UnitPalette, or that stands where no table is found, gets no brush at all: nothing is drawn, and the mod's plain ring isn't either,
    // the style being there. That was every symbol of the mod's: the battle viewer's plot, the deployment map's markers, the papers' and
    // the battle report's loss rows.
    //
    // So each icon object of the mod's says its UnitPalette (Of, as the game's GroupOfUnits.PaletteFor), and every view the mod loads
    // carries a table of its own under the game's key (Give, from Kit/XamlLoader): the same two brushes the icons had as UnitColorBrush,
    // the game's friendly and hostile map colours (CampaignMain.GetVisualPostureAndColour), ours and theirs failing that. A marker on the
    // game's map finds the mod's table first, its own root's, so the mod's symbols look the same wherever they stand.
    // (The other way in, IMapColorOverride, was not taken: the game darkens or lightens such a colour until it stands out by 4.5 to 1
    // from its light or dark map's ground, which is not our panels'.)
    internal static class IconPalette
    {
        public const string Key = "UnitPostureColors";

        private static Brush _ours, _theirs, _grey;
        private static bool _failed;

        // The palette of a symbol's posture, as the game's own groups say it.
        public static MapUnitPalette Of(MapVisualPosture posture)
        {
            switch (posture)
            {
                case MapVisualPosture.Enemy: return MapUnitPalette.Enemy;
                case MapVisualPosture.Allied: return MapUnitPalette.Friendly;
                case MapVisualPosture.Neutral: return MapUnitPalette.Neutral;
                default: return MapUnitPalette.Unknown;
            }
        }

        // The table put in a view's own resources (a view the mod loaded: a window, a strip, a marker). Never fails the view.
        public static void Give(FrameworkElement root)
        {
            if (root == null || _failed)
                return;
            try
            {
                root.Resources[Key] = Table();
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogWarning($"Unit symbols: the mod's colour table not given to its views ({e.Message}); its unit symbols may not show.");
            }
        }

        // A new campaign: the game may have read other map colours since.
        public static void Reset() => _ours = _theirs = _grey = null;

        private static ResourceDictionary Table()
        {
            // (A table a view, as the game gives each of its maps one; the brushes are shared.)
            Brush ours = _ours ?? (_ours = Side(MissionEditorViewModel.Side.Blue) ?? new SolidColorBrush(GameTheme.Ours));
            Brush theirs = _theirs ?? (_theirs = Side(MissionEditorViewModel.Side.Red) ?? new SolidColorBrush(GameTheme.Theirs));
            Brush grey = _grey ?? (_grey = new SolidColorBrush(GameTheme.IconGrey));
            var table = new ResourceDictionary();
            table[MapUnitPalette.Friendly.ToString()] = ours;
            table[MapUnitPalette.Allied.ToString()] = ours;
            table[MapUnitPalette.Enemy.ToString()] = theirs;
            table[MapUnitPalette.Neutral.ToString()] = grey;
            table[MapUnitPalette.Unknown.ToString()] = grey;
            table[MapUnitPalette.Dormant.ToString()] = grey;
            table[MapUnitPalette.Destroyed.ToString()] = grey;
            return table;
        }

        private static Brush Side(MissionEditorViewModel.Side side)
        {
            try
            {
                SolidColorBrush brush = CampaignMain.GetVisualPostureAndColour(side).Item2;
                return brush != null && brush.Color.A > 0 ? brush : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
