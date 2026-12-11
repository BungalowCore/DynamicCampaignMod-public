using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace DynamicCampaignMod.Core.Data
{
    // What bases stock and supply moves (0.18: by category, such as air-to-air missiles, torpedoes, anti-ship
    // missiles, depth charges, so that both sides can use the same class of weapons): a round of a class serves any
    // weapon of that class, whatever its nation or type (a captured base's stocks arm the captor's ships and aircraft).
    // Ships' and aircraft's own magazines stay by weapon (the battle needs them); only stocks are by class.
    internal enum SupplyClass
    {
        // Not a supply: pods, drop tanks, containers, paratroopers (carried, not used up), or unknown.
        None,
        AirToAir,
        SurfaceToAir,
        AntiShip,
        LandAttack,
        AirToGround,
        Torpedo,
        AntiSubmarine,
        Bomb,
        Rocket,
        LightShell,
        HeavyShell,
        Sonobuoy,
        Countermeasure,
    }

    internal static class SupplyClasses
    {
        // Air-launched surface-attack missiles with no sea-skimming run: anti-ship from this range up (the AS-4 and AS-6
        // Soviet standoff missiles dive on ships from far away), air-to-ground below (Maverick, radar-homing missiles).
        public const double AntiShipStandoffNm = 100;
        // Guns up to this calibre (mm) fire light shells (cannon: 20-35 mm); from it, heavy (40 mm and up).
        public const double HeavyShellMm = 40;

        // A weight per round (t) for moving it: fuel apart, a shell, sonobuoy or decoy is light, anything else heavy; 0.22
        // (SSM-heavy 5 t, SAM 1 t, torpedo 1.5 t: a convoy had lifted thousands of half-tonne SS-N-12s)
        // anti-ship missiles AntiShipRoundT, surface-to-air SamRoundT, torpedoes TorpedoRoundT.
        public const double HeavyRoundT = 0.5, LightRoundT = 0.03, AntiShipRoundT = 5, SamRoundT = 1, TorpedoRoundT = 1.5;

        public static readonly SupplyClass[] All = ((SupplyClass[])Enum.GetValues(typeof(SupplyClass))).Where(c => c != SupplyClass.None).ToArray();

        // The key a stock holds it under: the class's name ("AirToAir").
        public static string Key(SupplyClass c) => c.ToString();

        // A stock key's class: a class's name, else None (a weapon's own key, as saves before 0.18 held them).
        public static SupplyClass OfKey(string key) =>
            Enum.TryParse(key, out SupplyClass c) && Enum.IsDefined(typeof(SupplyClass), c) && c != SupplyClass.None && key == c.ToString() ? c : SupplyClass.None;

        public static bool IsClassKey(string key) => OfKey(key) != SupplyClass.None;

        // A weapon's class, from what its ammunition file says (IUnitCatalog.Weapon). ((1.0.1 package 5, item 13) `aircraft`:
        // judged as carried by an aircraft (a loadout's arming, its stores and its stock): a missile is air-launched there whatever its file says
        // (another mod's AIM-9M without [General] AirLaunched read as a SAM, a tutorial strike blocked at Sinop); the weapon itself is never
        // changed, so a ship's launcher of the same missile keeps its class and ratings.)
        public static SupplyClass Of(WeaponSpec weapon, bool aircraft = false)
        {
            if (weapon == null)
                return SupplyClass.None;
            switch (weapon.Category)
            {
                case AmmoCategory.Missile:
                    if (weapon.Primary == "AAW")
                        return weapon.AirLaunched || aircraft ? SupplyClass.AirToAir : SupplyClass.SurfaceToAir;
                    if (weapon.Primary == "ASW")
                        return SupplyClass.AntiSubmarine;
                    // An ASuW missile that can't attack ships (CanNotAttackTypes Vessel): a land-attack cruise missile.
                    if (!weapon.Asuw)
                        return weapon.Land ? SupplyClass.LandAttack : SupplyClass.None;
                    if (weapon.SeaSkimming)
                        return SupplyClass.AntiShip;
                    return (weapon.AirLaunched || aircraft) && weapon.RangeNm < AntiShipStandoffNm ? SupplyClass.AirToGround : SupplyClass.AntiShip;
                case AmmoCategory.Torpedo:
                    return SupplyClass.Torpedo;
                case AmmoCategory.AntiSubmarine:
                    return SupplyClass.AntiSubmarine;
                case AmmoCategory.Bomb:
                    return SupplyClass.Bomb;
                case AmmoCategory.Rocket:
                    return SupplyClass.Rocket;
                case AmmoCategory.Gun:
                    return CalibreMm(weapon.Key) < HeavyShellMm ? SupplyClass.LightShell : SupplyClass.HeavyShell;
                case AmmoCategory.Sonobuoy:
                    return SupplyClass.Sonobuoy;
                case AmmoCategory.Countermeasure:
                    return SupplyClass.Countermeasure;
                default:
                    return SupplyClass.None;
            }
        }

        // A gun's calibre (mm) from its ammunition's name: "usn_cal_127mm", "wp_152mm_2a33"; inches "usn_cal_3in50" (3 in),
        // "usn_cal_05in" (0.5 in); unknown: heavy.
        public static double CalibreMm(string ammo) => Calibres.GetOrAdd(ammo ?? "", ParseCalibreMm);

        // By ammunition name (a class is looked up for every weapon each time a stock is drawn on).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, double> Calibres = new System.Collections.Concurrent.ConcurrentDictionary<string, double>();

        private static double ParseCalibreMm(string ammo)
        {
            string key = ammo.ToLowerInvariant();
            Match mm = Regex.Match(key, @"(\d+)mm");
            if (mm.Success && double.TryParse(mm.Groups[1].Value, out double millimetres))
                return millimetres;
            Match inches = Regex.Match(key, @"_(\d+)in");
            if (inches.Success)
            {
                string digits = inches.Groups[1].Value;
                // "05in": half an inch; "3in50", "5in38": 3 and 5 inches.
                double value = digits.StartsWith("0") && digits.Length > 1 ? double.Parse(digits.Substring(1)) / Math.Pow(10, digits.Length - 1) : double.Parse(digits);
                return value * 25.4;
            }
            return 1000;
        }

        public static double TonsPerRound(SupplyClass c) => c switch
        {
            SupplyClass.LightShell or SupplyClass.HeavyShell or SupplyClass.Sonobuoy or SupplyClass.Countermeasure => LightRoundT,
            SupplyClass.AntiShip => AntiShipRoundT,
            SupplyClass.SurfaceToAir => SamRoundT,
            SupplyClass.Torpedo => TorpedoRoundT,
            _ => HeavyRoundT,
        };

        // As the panels name it.
        public static string Name(SupplyClass c) => c switch
        {
            SupplyClass.AirToAir => "Air-to-air missiles",
            SupplyClass.SurfaceToAir => "Surface-to-air missiles",
            SupplyClass.AntiShip => "Anti-ship missiles",
            SupplyClass.LandAttack => "Land-attack cruise missiles",
            SupplyClass.AirToGround => "Air-to-ground missiles",
            SupplyClass.Torpedo => "Torpedoes",
            SupplyClass.AntiSubmarine => "ASW weapons (depth charges, ASW rockets)",
            SupplyClass.Bomb => "Bombs",
            SupplyClass.Rocket => "Rockets",
            SupplyClass.LightShell => "Light shells (under 40 mm)",
            SupplyClass.HeavyShell => "Heavy shells (40 mm and up)",
            SupplyClass.Sonobuoy => "Sonobuoys",
            SupplyClass.Countermeasure => "Countermeasures",
            _ => "Other",
        };

        // As a sentence names it, short ("no torpedoes, light shells in stock"; "ASW weapons" kept).
        public static string Lower(SupplyClass c)
        {
            string name = Name(c);
            int bracket = name.IndexOf(" (");
            if (bracket > 0)
                name = name.Substring(0, bracket);
            return name.Length > 1 && char.IsLower(name[1]) ? char.ToLowerInvariant(name[0]) + name.Substring(1) : name;
        }

        // Weapons by their own key (a loadout, a ship's load) as rounds by class; weapons of no class left out.
        // ((Item 13) `aircraft`: an aircraft's loadout or flight, Of's.)
        public static Dictionary<string, int> ByClass(IUnitCatalog catalog, IEnumerable<KeyValuePair<string, int>> weapons, bool aircraft = false)
        {
            var byClass = new Dictionary<string, int>();
            foreach (var weapon in weapons)
            {
                SupplyClass c = Of(catalog.Weapon(weapon.Key), aircraft);
                if (c == SupplyClass.None || weapon.Value == 0)
                    continue;
                string key = Key(c);
                byClass[key] = (byClass.TryGetValue(key, out int n) ? n : 0) + weapon.Value;
            }
            return byClass;
        }

        // A stock key, whatever it is (a class, or a weapon's own key from a save before 0.18), as a class's key; null if
        // of no class.
        public static string KeyFor(IUnitCatalog catalog, string key)
        {
            if (IsClassKey(key))
                return key;
            SupplyClass c = Of(catalog.Weapon(key));
            return c == SupplyClass.None ? null : Key(c);
        }
    }
}
