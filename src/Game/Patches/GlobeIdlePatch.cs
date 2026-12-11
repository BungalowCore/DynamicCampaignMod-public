using System;
using System.Collections.Generic;
using System.Reflection;
using DynamicCampaignMod.UI.Map;
using HarmonyLib;
using MapControl;
using MapCamera = SeaPower.LiveMap.MapCamera;
using MapGeometryCamera = SeaPower.LiveMap.MapGeometryCamera;
using MapRect = SeaPower.LiveMap.MapRect;
using MapScene = SeaPower.LiveMap.MapScene;

namespace DynamicCampaignMod.Game.Patches
{
    // ((Globe map, package 5: the map no longer rendered when nothing changed or when it is covered) The campaign globe's two game
    // cameras skip their whole LateUpdate while UI/Map/GlobeIdle says Asleep, and only they (the identity of the globe's own terrain camera and
    // line camera: every other map of the game, a battle's included, renders as ever). Skipped whole or not at all: the line camera's ECS sync
    // builds immediate draw commands that live one frame (a sync without its render, or a render without its sync, drops or doubles lines), and
    // the terrain camera's OnUpdate is how the terrain follows the view (frozen, right only while the view stands, which a pan's wake ends).
    // Some game members whose calls change what the cameras draw wake it (postfixes): a source marked dirty, all sources invalidated, a
    // geometry layer shown or hidden, a terrain tile's heights arriving, a tile added to or taken from the terrain's scene. (The view, the
    // palette, the paths registered and the input are events: GlobeIdle subscribes to them.) (NOT every change is
    // hooked: the game's Noesis shapes (MapPath, MapPolyline, MapPolygon, MapEllipse) are polled by the line sync for their geometry, style,
    // opacity and visibility with no event at all; a change to one is drawn at the next input wake (a click, the wheel or a key anywhere on
    // the screen, GlobeIdle) or at the latest at the next heartbeat (a quarter second). Postfixes on their setters (MapEllipse.MarkDirty, the
    // path's style, MapPolygon.FillChanged) are the backstop if that proves not enough; not made now, they may fire every frame in a battle.
    // Nor are MapSourceSet.Add, Remove and Clear at run time: fine today, the globe's sources are handed over at its construction (GlobeMap,
    // and package 3's lines); a source added later is drawn when it first renders (MarkDirty) or at the heartbeat.)
    // Patched by hand (Apply, from Plugin's DeferredPatcher), all or nothing: the wakes first, the two prefixes last and only if every wake is
    // in; anything missing is one error line and no prefix, the game rendering every frame as before. Each prefix: a field read, and only
    // while asleep an identity compare; nothing allocated.
    internal static class GlobeIdlePatch
    {
        public static void Apply(Harmony harmony)
        {
            if (!GlobeIdle.On)
            {
                Plugin.Log.LogInfo("Globe idle: switched off (GlobeIdle.On); the campaign globe renders every frame.");
                return;
            }
            var wakes = new (string What, Func<MethodBase> Original, string Postfix)[]
            {
                ("MapRenderable.MarkDirty", () => AccessTools.Method(typeof(MapRenderable), nameof(MapRenderable.MarkDirty)), nameof(DirtyPostfix)),
                ("MapSourceSet.InvalidateAll", () => AccessTools.Method(typeof(MapSourceSet), nameof(MapSourceSet.InvalidateAll)), nameof(SourcesPostfix)),
                ("MapGeometryStore.SetLayerVisible", () => AccessTools.Method(typeof(MapGeometryStore), nameof(MapGeometryStore.SetLayerVisible)), nameof(LayersPostfix)),
                ("MapRect.SetHeightmap", () => AccessTools.Method(typeof(MapRect), nameof(MapRect.SetHeightmap)), nameof(TilesPostfix)),
                ("MapScene.Register", () => AccessTools.Method(typeof(MapScene), "Register"), nameof(TilesPostfix)),
                ("MapScene.Unregister", () => AccessTools.Method(typeof(MapScene), "Unregister"), nameof(TilesPostfix)),
            };
            var missing = new List<string>();
            foreach (var (what, original, postfix) in wakes)
            {
                try
                {
                    MethodBase target = original() ?? throw new MissingMethodException(what);
                    harmony.Patch(target, postfix: new HarmonyMethod(AccessTools.Method(typeof(GlobeIdlePatch), postfix)));
                }
                catch (Exception e)
                {
                    missing.Add($"{what} ({e.GetBaseException().Message})");
                }
            }
            if (missing.Count > 0)
            {
                Plugin.Log.LogError($"Globe idle: not patched, a wake is missing: {string.Join(", ", missing)}. The campaign globe renders every frame, as before (the mod goes on).");
                return;
            }
            try
            {
                MethodBase terrain = AccessTools.Method(typeof(MapCamera), "LateUpdate") ?? throw new MissingMethodException("MapCamera.LateUpdate");
                MethodBase lines = AccessTools.Method(typeof(MapGeometryCamera), "LateUpdate") ?? throw new MissingMethodException("MapGeometryCamera.LateUpdate");
                harmony.Patch(terrain, prefix: new HarmonyMethod(AccessTools.Method(typeof(GlobeIdlePatch), nameof(TerrainPrefix))));
                try
                {
                    harmony.Patch(lines, prefix: new HarmonyMethod(AccessTools.Method(typeof(GlobeIdlePatch), nameof(LinesPrefix))));
                }
                catch
                {
                    // (Never one camera skipped without the other: the terrain's prefix taken off again.)
                    harmony.Unpatch(terrain, AccessTools.Method(typeof(GlobeIdlePatch), nameof(TerrainPrefix)));
                    throw;
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Globe idle: not patched ({e.GetBaseException().Message}). The campaign globe renders every frame, as before (the mod goes on).");
                return;
            }
            GlobeIdle.Patched = true;
            Plugin.Log.LogInfo($"Globe idle: patched MapCamera.LateUpdate and MapGeometryCamera.LateUpdate (skipped whole, only the campaign globe's own two cameras, "
                               + $"while it is still: the clock paused or the Guide over it), and {wakes.Length} wakes ({string.Join(", ", Array.ConvertAll(wakes, w => w.What))}).");
        }

        // The terrain's camera: its OnUpdate (the terrain following the view), heights, scene and render, all or none.
        private static bool TerrainPrefix(MapCamera __instance) => !GlobeIdle.Asleep || !ReferenceEquals(__instance, GlobeIdle.Terrain);

        // The lines' camera: the ECS sync (MapGeometryLayer.OnCameraUpdate), the render and the pick render, all or none.
        private static bool LinesPrefix(MapGeometryCamera __instance) => !GlobeIdle.Asleep || !ReferenceEquals(__instance, GlobeIdle.Geometry);

        private static void DirtyPostfix() => GlobeIdle.Wake(GlobeIdle.Dirty);
        private static void SourcesPostfix() => GlobeIdle.Wake(GlobeIdle.Sources);
        private static void LayersPostfix() => GlobeIdle.Wake(GlobeIdle.Layers);
        private static void TilesPostfix() => GlobeIdle.Wake(GlobeIdle.Tiles);
    }
}
