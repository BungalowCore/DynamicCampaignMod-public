using System;
using DynamicCampaignMod.Core.Geo;
using Unity.Mathematics;
using MapThemeSetting = SeaPower.LiveMap.MapThemeSetting;
using SolarPosition = SeaPower.SolarPosition;
using ThemeMode = SeaPower.LiveMap.ThemeMode;

namespace DynamicCampaignMod.UI.Map
{
    // ((Globe map, package 2; day and night: the game's own) The game's own day and night on the campaign
    // globe: GlobeMap's palette is made as the battle map's (SceneMapViewModel: ThemeMode.Auto with a clock), the clock being the campaign's.
    // The game reads that clock EVERY FRAME (MapGeometryOverlay.Poll -> MapPalette.Tick), so it only returns this field; the sun is worked out
    // here only when the campaign's time has moved (CampaignUI.Tick, a few times a second), with the game's own SolarPosition, so the
    // terminator is the battle's. The campaign's clock is read as UTC (as Core/Intel/Satellites does). The whole map's dark palette (the
    // battle's autoDark, from its 3D sky) stays off: the campaign has no sky, and the game's fallback (night at the view's centre) would restyle
    // the whole map when a pan crosses the terminator, and would set the terrain shader's forced night.
    internal static class GlobeSun
    {
        private static double3 _subsolar = new double3(1, 0, 0);
        private static DateTime _at = DateTime.MinValue;
        // (The game's MapPalette, every frame: a field read.)
        public static readonly Func<double3> Clock = () => _subsolar;
        public static readonly Func<bool> NeverDark = () => false;
        // ((The day and night cycle as a layer that can be switched) The palette's setting
        // (GlobeMap makes its palette with it; the game reads its Theme every frame, MapPalette.Tick): Auto, the terminator from the clock;
        // Light, the whole globe lit, no terminator. The map layers' "Day and night" switch (IntelLayers, ModOptions.ShowDayNight).
        public static readonly MapThemeSetting Setting = new MapThemeSetting { Theme = ThemeMode.Auto };

        // (GlobeMap before its palette is made; the switch when flipped.) Written only when it differs: the setting tells its listeners.
        public static void Show(bool dayAndNight)
        {
            ThemeMode wanted = dayAndNight ? ThemeMode.Auto : ThemeMode.Light;
            if (Setting.Theme != wanted)
            {
                Setting.Theme = wanted;
                // ((Package 5) A still globe rendered again in its new light (GlobeIdle; the palette's own Changed wakes it too).)
                GlobeIdle.Wake(GlobeIdle.DayNight);
            }
        }

        // (CampaignUI.Attach) The sun now, said once in the log for the owner's check: the game's figure and the mod's own (Core/Geo/Subsolar)
        // side by side: the latitudes agree; the longitudes differ by the game's own offset (it reckons sidereal time from the sun's true
        // longitude, Core/Geo/Subsolar: under 2.1 degrees, 1.7 on 1985-05-04). More than that: the clock was handed over wrongly.
        public static void Start(DateTime utc)
        {
            _at = DateTime.MinValue;
            Update(utc);
            double lat = math.degrees(math.asin(math.clamp(_subsolar.z, -1, 1))), lon = math.degrees(math.atan2(_subsolar.y, _subsolar.x));
            var (ownLat, ownLon) = Subsolar.Point(utc);
            Plugin.Log.LogInfo($"Globe sun: the campaign's clock {utc:yyyy-MM-dd HH:mm} read as UTC; the sun overhead at {lat:0.0}/{lon:0.0} (noon there; "
                               + $"the mod's own reckoning {ownLat:0.0}/{ownLon:0.0}).");
        }

        // (CampaignUI.Tick) Worked out only when the clock moved.
        public static void Update(DateTime utc)
        {
            if (utc == _at)
                return;
            _at = utc;
            _subsolar = SolarPosition.SubsolarDirection(utc.Year, utc.Month, utc.Day, utc.TimeOfDay.TotalHours);
        }
    }
}
