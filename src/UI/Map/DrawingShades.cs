using System;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using SeaPower.LiveMap;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.UI.Map
{
    // (Game 0.9) The colour of the map drawings' marks and labels.
    //
    // Until 0.8.7 a drawing's template coloured it from its ColorPreset through a converter. Since 0.9 a marker's cross, an area's corner,
    // a text and a ruler's distance and heading take a brush the drawing holds itself ("Brush", "LabelBrush"), which only its "shade" step
    // sets (the internal IShadedDrawing.Shade(MapPalette): the colour for the map's palette where the drawing stands, day or night). The
    // game's own maps run it for every drawing at every frame (MapDrawingLayer.Update, internal). The mod's drawing tools update the
    // drawings themselves (DrawingTools.Frame: an area only when a corner moved) and make the saved ones again without the game's tools
    // (Restore), so none of theirs was ever shaded: a campaign's saved markers, corners and texts came back with no brush, not drawn, and
    // its rulers without their figures.
    //
    // Shade is that step, for one drawing, with the layer's own palette: two delegates made once (the layer's private Palette, the
    // drawings' internal Shade), so a frame costs a call a drawing and no reflection. If the game's members are gone the drawings are
    // left as they are, told once.
    internal static class DrawingShades
    {
        private static Func<MapDrawingLayer, MapPalette> _paletteOf;
        private static Action<IDrawing, MapPalette> _shade;
        private static Type _shaded;
        private static bool _tried, _failedTold;

        // The layer's palette for this frame (null: not to be had; Shade then does nothing).
        public static MapPalette PaletteOf(MapDrawingLayer layer)
        {
            if (!Ready() || layer == null)
                return null;
            try
            {
                return _paletteOf(layer);
            }
            catch (Exception e)
            {
                Failed(e.Message);
                return null;
            }
        }

        // One drawing given its brush for `palette` (a line, a ring or an area has none to take: left alone).
        public static void Shade(IDrawing drawing, MapPalette palette)
        {
            if (palette == null || _shade == null || drawing == null || !_shaded.IsInstanceOfType(drawing))
                return;
            try
            {
                _shade(drawing, palette);
            }
            catch (Exception e)
            {
                // (Never the drawing's loss: DrawingTools.Frame drops a drawing whose update throws.)
                Failed(e.Message);
            }
        }

        private static bool Ready()
        {
            if (_tried)
                return _shade != null;
            _tried = true;
            try
            {
                MethodInfo getter = AccessTools.PropertyGetter(typeof(MapDrawingLayer), "Palette");
                Type shaded = DynamicCampaignMod.Game.GameTypes.ByName("SeapowerUI.ViewModels.IShadedDrawing");
                MethodInfo shade = shaded?.GetMethod("Shade", new[] { typeof(MapPalette) });
                if (getter == null || shade == null)
                {
                    Failed("MapDrawingLayer.Palette or IShadedDrawing.Shade not found");
                    return false;
                }
                _paletteOf = (Func<MapDrawingLayer, MapPalette>)Delegate.CreateDelegate(typeof(Func<MapDrawingLayer, MapPalette>), getter);
                ParameterExpression drawing = Expression.Parameter(typeof(IDrawing), "drawing"), palette = Expression.Parameter(typeof(MapPalette), "palette");
                _shade = Expression.Lambda<Action<IDrawing, MapPalette>>(Expression.Call(Expression.Convert(drawing, shaded), shade, palette), drawing, palette).Compile();
                _shaded = shaded;
                return true;
            }
            catch (Exception e)
            {
                _shade = null;
                Failed(e.Message);
                return false;
            }
        }

        private static void Failed(string why)
        {
            _shade = null;
            if (_failedTold)
                return;
            _failedTold = true;
            Plugin.Log.LogWarning($"Map drawings: their colours can't be set as the game now sets them ({why}); saved markers, texts and rulers' figures may not show.");
        }
    }
}
