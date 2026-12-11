using System.Reflection;
using DynamicCampaignMod.UI.Map;
using HarmonyLib;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // ((The range ring could show no circle) The range ring's circle on the campaign globe. The game writes a ring's
    // 128 points whenever its centre or radius is set (RingDrawing.WriteGeometry, private), in the battle grid of the last mission loaded
    // (GeoPosition.GridCircle): on the campaign globe not a ring through the point clicked. After each such write the campaign's own points
    // go over them (UI/Map/DrawingReadings.Circle: the great-circle distance centre to edge), so the ring being dragged is right too, not
    // only the finished ones DrawingTools.Frame looks after.
    // Only with the campaign's globe up (GlobeMap.On: a field read, then nothing; a battle's map and its rings are never touched). Never
    // essential: without it (the method gone in a later game) the finished rings are still put right from DrawingTools.Frame, and a ring
    // being dragged shows the game's own circle until its second click.
    [HarmonyPatch]
    internal static class RingCirclePatch
    {
        private static MethodBase TargetMethod() => AccessTools.Method(typeof(RingDrawing), "WriteGeometry");

        private static void Postfix(RingDrawing __instance)
        {
            if (GlobeMap.On)
                DrawingReadings.Circle(__instance);
        }
    }
}
