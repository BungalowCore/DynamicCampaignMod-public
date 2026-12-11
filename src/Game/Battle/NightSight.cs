using System;
using System.Collections.Generic;
using SeaPower;

namespace DynamicCampaignMod.Game.Battle
{
    // (Game 0.9) Whether an aircraft sees at night, for the battle AI's night rules (strikes, searches, CAP: BattleSession.AirOps and .Decks).
    // Until 0.8.7 the mod asked the game (LoadoutSummary.HasNightCapableSensors for a loadout, SensorUtils.HasNightCapableSensors for a unit):
    // a radar, an infrared sensor, or a visual sensor with any night vision at all. Game 0.9 gave the plain eye and plain optics a night
    // vision of 0.05 ("very slight night vision", systems/sensors.ini [Eyes], [Optics]) and kept its test at "more than nothing", so every
    // aircraft with eyes now passes it: 141 of 287, day fighters and day bombers among them, which would be sent out at night to see a
    // twentieth of what they see by day. The mod keeps the meaning the rule had: a visual sensor counts only when its night vision is more
    // than the naked eye's (NakedEye). Everything else is the game's own test, asked of the game.
    //
    // The scan of a loadout is the game's (LoadoutSummary.ScanLoadoutNightSensors, game 0.9.2), with that one difference: the
    // aircraft's own sensors less those the loadout removes, the sensors the loadout switches on, and the sensors in the pods it hangs.
    // Anything failing gives the game's own answer back.
    internal static class NightSight
    {
        // The night vision of the game's [Eyes] and [Optics] since 0.9. A visual sensor must have more to count as a night sensor
        // (the game's low-light cameras and sights have 0.1 and up; the F-14's TCS has 0.05 too, and the F-14 has its radar).
        public const float NakedEye = 0.05f;

        private static readonly Dictionary<(string, string), bool> Cache = new Dictionary<(string, string), bool>();

        // A loadout of an aircraft type (its ini): at surface targets, or at air targets (`airTargets`: a surface-search radar doesn't count).
        public static bool OfLoadout(IniHandler unitIni, string loadoutName, bool airTargets)
        {
            if (unitIni == null)
                return false;
            loadoutName = loadoutName ?? string.Empty;
            var key = (unitIni.getFilePath() ?? string.Empty, airTargets ? loadoutName + "|air" : loadoutName);
            if (Cache.TryGetValue(key, out bool known))
                return known;
            bool sees;
            try
            {
                sees = Scan(unitIni, loadoutName, airTargets);
            }
            catch (Exception)
            {
                sees = LoadoutSummary.HasNightCapableSensors(unitIni, loadoutName, airTargets);
            }
            Cache[key] = sees;
            return sees;
        }

        // An aircraft in the battle, by the sensors it has now (a destroyed one doesn't count), as SensorUtils.HasNightCapableSensors.
        public static bool OfUnit(ObjectBase unit, bool airTargets)
        {
            if (unit?._obp?._sensorSystems == null)
                return false;
            foreach (SensorSystem sensor in unit._obp._sensorSystems)
            {
                if (sensor == null || sensor.IsDestroyed)
                    continue;
                switch (sensor._systemType)
                {
                    case BaseSystem.SystemType.SensorSearchRadar:
                    case BaseSystem.SystemType.SensorFCRadar:
                        if (!airTargets || !(sensor is SensorSystemRadar radar) || radar.CanSeeAirTargets)
                            return true;
                        break;
                    case BaseSystem.SystemType.SensorInfrared:
                        return true;
                    case BaseSystem.SystemType.SensorVisual:
                        if (sensor is SensorSystemVisual visual && visual._nightVisionLevel > NakedEye)
                            return true;
                        break;
                }
            }
            return false;
        }

        // A new campaign battle: the unit files may have changed since the last (a mod switched on or off in between).
        public static void Reset() => Cache.Clear();

        private static bool Scan(IniHandler unitIni, string loadoutName, bool airTargets)
        {
            bool named = !string.IsNullOrEmpty(loadoutName) && loadoutName != "None";
            if (unitIni.doesSectionExist("SensorSystems"))
            {
                var removed = new HashSet<int>();
                if (named)
                    foreach (int index in unitIni.readValue("WeaponSystems", loadoutName + "_SensorsToRemove", new List<int>(), performLogging: false))
                        removed.Add(index);
                int count = unitIni.readValue("SensorSystems", "NumberOfSensorSystems", 1);
                foreach (string section in unitIni.getNamesOfAllSections())
                    if (section.StartsWith("SensorSystem", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(section.Substring("SensorSystem".Length).Split('_')[0], out int number) && number >= 1 && number <= count
                        && !removed.Contains(number) && Sees(unitIni, section, airTargets))
                        return true;
            }
            if (!named)
                return false;
            int systems = unitIni.readValue("WeaponSystems", "NumberOfWeaponSystems", 0);
            for (int i = 1; i <= systems; i++)
            {
                string system = $"WeaponSystem{i}", fitted = system + loadoutName;
                bool hasFit = unitIni.doesSectionExist(fitted);
                string stationsOf = hasFit ? fitted : system;
                if (hasFit && unitIni.doesKeyExist(fitted, "EnableSensorSystems"))
                    foreach (string enabled in unitIni.readValue(fitted, "EnableSensorSystems", "").Split(','))
                        if (!string.IsNullOrWhiteSpace(enabled) && Sees(unitIni, enabled.Trim(), airTargets))
                            return true;
                int stations = unitIni.readValue(system, "NumberOfStations", 0);
                for (int k = 1; k <= stations; k++)
                {
                    string store = Utils.ResolveDateBasedAmmo(unitIni, unitIni.readValue(stationsOf, $"Station{k}", "").Split('|')[0]);
                    if (string.IsNullOrEmpty(store))
                        continue;
                    IniHandler pod = Utils.openIniFile("/ammunition", "/" + store + ".ini", logErrors: false);
                    if (pod == null || !pod.doesSectionExist("SensorSystems") || !pod.readValue("General", "Type", "").Equals("Container", StringComparison.OrdinalIgnoreCase))
                        continue;
                    int podSensors = pod.readValue("SensorSystems", "NumberOfSensorSystems", 0);
                    for (int l = 1; l <= podSensors; l++)
                        if (Sees(pod, "SensorSystem" + l, airTargets))
                            return true;
                }
            }
            return false;
        }

        // One sensor section of a unit's or a pod's ini: the game's own test (SimpleObjectParameters.IsNightCapableSensorSection), and for a
        // visual sensor its night vision above the naked eye's (the section's own value, else its system's in systems/sensors.ini, as the game reads it).
        private static bool Sees(IniHandler ini, string section, bool airTargets)
        {
            if (!SimpleObjectParameters.IsNightCapableSensorSection(ini, section, airTargets))
                return false;
            if (ini.readValue(section, "Type", "") != "Visual")
                return true;
            float level = 0f;
            string system = ini.readValue(section, "SystemName", "");
            IniHandler sensors = Utils.openVirtualIniFile("systems", "sensors", "sensors");
            if (system.Length > 0 && sensors != null && sensors.doesSectionExist(system))
                level = sensors.readValue(system, "NightVisionLevel", 0f, performLogging: false);
            level = ini.readValue(section, "NightVisionLevel", level, performLogging: false);
            return level > NakedEye;
        }
    }
}
