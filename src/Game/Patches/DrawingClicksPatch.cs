using System;
using System.Collections.Generic;
using System.Reflection;
using DynamicCampaignMod.Core.Geo;
using DynamicCampaignMod.Game.Mirror;
using DynamicCampaignMod.Game.Session;
using HarmonyLib;
using SeaPower;
using SeapowerUI.ViewModels;

namespace DynamicCampaignMod.Game.Patches
{
    // (0.24.1, B5; players: "a line or area drawn across the date line stretches round the world") The game's drawing tools on the
    // campaign map. The map hands a click to its tool as a GeoPosition with the longitude folded into -180..180
    // (InteractionStateBroker.HandledEvent: ViewToLocation -> MapToLocation), so a click east of 180° (190) arrives as -170. A ruler
    // from 175 to -170, an area with corners either side, a ring whose edge is across the line: their points are 345° apart for the
    // game, which draws a line by shifting it by its first point's offset alone (MapPath.GetLongitudeOffset) and measures a ruler
    // or a ring in flat degrees (GeoPosition.GetDistanceInDeg): the line runs the long way round and the distance is wrong. The
    // tools run in the tactical battle map too, where nothing crosses 180°.
    // The click is put in the theatre again (GeoBounds.Continuous: 190 for -170), as the right-click orders' are, before a tool sees
    // it: every point of a drawing is then within 180° of the others, and the map places the drawing's elements in the longitudes
    // the campaign runs on (as it does the route lines). Only on the campaign map (CampaignSession.Active; a battle has its own).
    [HarmonyPatch]
    internal static class DrawingClicksPatch
    {
        // The tools that place points: ruler, range ring, marker, area, text (and moving a text's place).
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (Type tool in new[]
                     {
                         typeof(RulerInteractionState), typeof(RingInteractionState), typeof(MarkerInteractionState),
                         typeof(PolygonInteractionState), typeof(TextInteractionState), typeof(EditTextInteractionState),
                     })
                yield return AccessTools.Method(tool, nameof(InteractionState.MouseAction));
        }

        private static bool Prefix(ref GeoPosition mousePosition, ref Noesis.HitTestResultBehavior __result)
        {
            // ((Rework E2: no control except STOP) No drawing while a fast-forward runs: the click goes nowhere.)
            if (CampaignSession.Active && FastForwarding.Active)
            {
                __result = Noesis.HitTestResultBehavior.Stop;
                return false;
            }
            try
            {
                if (!CampaignSession.Active)
                    return true;
                GeoPoint at = GameGeo.FromGame(mousePosition._latitude, mousePosition._longitude);
                mousePosition._longitude = at.Lon;
            }
            catch (Exception e)
            {
                if (!_failedLogged)
                    Plugin.Log.LogWarning($"Drawing click not put in the theatre: {e.Message}");
                _failedLogged = true;
            }
            return true;
        }

        private static bool _failedLogged;
    }
}
