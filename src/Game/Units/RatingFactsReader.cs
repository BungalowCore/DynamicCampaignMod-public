using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using SeaPower;

namespace DynamicCampaignMod.Game.Units
{
    // (0.26, own ratings) What the mod's own ratings (Core/Data/Ratings) are computed from, read from the game's files as the game reads
    // them (its IniHandler; tools/UnitSnapshot compiles this file unchanged, so the tests' snapshot has the same):
    // - a unit's [SensorSystemN] (N up to NumberOfSensorSystems, at least 30, as UnitCatalog reads its ECM) of Type Radar, Sonar, ECM or
    //   MAD, each with its SystemName's entry in systems/sensors.ini (Type, Role, MaxRange, ActiveRange, PassiveRange, SignalProcessing,
    //   MaxConvergenceZones, JamChance, DatalinkGuidance, TargetChannels, WeaponChannels);
    // - a ship's [WeaponSystemN] in each loadout (the section the game's loader picks, WeaponLoad.Section) of Type Missile, CIWS, Gun or
    //   Chaff: its ammunition (its magazine's Ammunition<i> and its own Ammunition, DateBased_ ones for the weapons' year), its
    //   AssociatedSensors and its SystemName's MissileInterceptChance and FireRate in systems/weapons.ini;
    // - its [SensorData] BaseNoise;
    // - a weapon's [Guidance] GuidanceType and MidCourseCorrection, [General] Type ASROC, and a sonobuoy's [OnBoardSystems] Sonar.
    // sensors.ini and weapons.ini are read as ShipStores reads weapons.ini: merged across the enabled folders (the game's virtual file).
    internal static class RatingFactsReader
    {
        private static readonly string[] SensorKinds = { "Radar", "Sonar", "ECM", "MAD" };
        private static readonly string[] SystemTypes = { "Missile", "CIWS", "Gun", "Chaff" };

        // A number of a section's key as the ratings generator read it (invariant, a float), null when missing or unreadable.
        private static double? Number(IniHandler ini, string section, string key)
        {
            if (ini == null || !ini.doesSectionExist(section) || !ini.doesKeyExist(section, key))
                return null;
            string text = ini.readValue(section, key, "", performLogging: false).Trim();
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : (double?)null;
        }

        private static string Text(IniHandler ini, string section, string key) =>
            ini == null || !ini.doesSectionExist(section) ? "" : (ini.readValue(section, key, "", performLogging: false) ?? "").Trim();

        // The unit's sensors a rating reads.
        public static List<SensorFact> Sensors(IniHandler unit)
        {
            var list = new List<SensorFact>();
            if (unit == null)
                return list;
            IniHandler sensors = SensorsIni();
            int count = unit.readValue("SensorSystems", "NumberOfSensorSystems", 0, performLogging: false);
            for (int i = 1; i <= Math.Max(count, 30); i++)
            {
                string section = "SensorSystem" + i;
                if (!unit.doesSectionExist(section))
                    continue;
                string kind = Text(unit, section, "Type");
                if (!SensorKinds.Any(k => k.Equals(kind, StringComparison.OrdinalIgnoreCase)))
                    continue;
                list.Add(Sensor(sensors, section, kind, Text(unit, section, "SystemName")));
            }
            return list;
        }

        // A sensor's sensors.ini entry (none: its figures null, as the game would find none).
        private static SensorFact Sensor(IniHandler sensors, string slot, string kind, string name) => new SensorFact
        {
            Slot = slot, Kind = kind, Name = name,
            Type = Text(sensors, name, "Type"), Role = Text(sensors, name, "Role"),
            MaxRangeKm = Number(sensors, name, "MaxRange"), ActiveKm = Number(sensors, name, "ActiveRange"), PassiveKm = Number(sensors, name, "PassiveRange"),
            SignalProcessing = Number(sensors, name, "SignalProcessing"), ConvergenceZones = Number(sensors, name, "MaxConvergenceZones"),
            JamChance = Number(sensors, name, "JamChance"), TargetChannels = Number(sensors, name, "TargetChannels"), WeaponChannels = Number(sensors, name, "WeaponChannels"),
            Datalink = Text(sensors, name, "DatalinkGuidance").Equals("True", StringComparison.OrdinalIgnoreCase),
            // ((0.26, auto-resolve step 7b) The burn-through figures: RadarRecord / EcmRecord's PeakPower, Gain, Frequency, Frequencies,
            // JamResistance, JamEffectiveness.)
            PeakPowerKw = Number(sensors, name, "PeakPower"), GainDb = Number(sensors, name, "Gain"),
            JamResistance = Number(sensors, name, "JamResistance"), JamEffectiveness = Number(sensors, name, "JamEffectiveness"),
            Frequency = Text(sensors, name, "Frequency"), Frequencies = Text(sensors, name, "Frequencies"),
        };

        // (0.26, auto-resolve step 7b) A unit's radar cross-section (m²), as the game's SensorData reads it: [SensorData] RCS, a number or a
        // name of sensors.ini's [RCS] table (SemiSmall 10, Medium 100 ...); `fallback` when none.
        public static double Rcs(IniHandler unit, double fallback)
        {
            string text = Text(unit, "SensorData", "RCS");
            if (text.Length == 0)
                return fallback;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n))
                return n;
            return Number(SensorsIni(), "RCS", text) ?? fallback;
        }

        // (Rework O1: the campaign map's real sensors) What a unit sees with and how it is seen (Core/Data/SightFacts), read as the
        // game reads it:
        // - each [SensorSystemN] (as Sensors: N up to NumberOfSensorSystems, at least 30) of Type Radar with its sensors.ini entry (Sensor's
        //   figures, and MinAltitude, MaxAltitude, SubClutterVisibility, LookDownMultiplier: RadarRecord, SensorSystemRadar).
        //   Never the unit's own section over them: the game's radar takes every figure from sensors.ini by its SystemName
        //   (RadarParameters from its RadarRecord; LookDownMultiplier from sensors.ini too) and reads from the unit's section only its mount,
        //   slave and view arcs, unlike its visual sensors (below);
        // - each of Type Visual: its SystemName's sensors.ini VIDRangeMultiplier, MaxRangeMultiplier and LookDownMultiplier, the unit's own section
        //   over them, the second at least the first (SensorSystemVisual.LoadFromInI); with no SystemName the game takes the section's own name,
        //   no sensors.ini entry: 1, 1 and 1, the plain eye;
        // - [SensorData] RCS (Rcs: the game's Medium, 100, when none) and VisualIdentificationRange (nm, the game's 10 when none);
        // - sensors.ini [RCS] MinDetectableReturnPowerRadar (RCSValues' 2E-14 kW when none);
        // - (Rework O2: ESM on the player's side reads each unit's game ESM) each of Type ESM with its sensors.ini entry
        //   (Sensor's Type, Gain, Frequencies; AngularResolution, OverHorizonMultiplier: the game's EsmRecord / ESMParameters, every figure from
        //   sensors.ini by its SystemName as a radar's).
        // An empty SightFacts for no unit file.
        public static SightFacts Sight(IniHandler unit)
        {
            var sight = new SightFacts();
            if (unit == null)
                return sight;
            IniHandler sensors = SensorsIni();
            int count = unit.readValue("SensorSystems", "NumberOfSensorSystems", 0, performLogging: false);
            for (int i = 1; i <= Math.Max(count, 30); i++)
            {
                string section = "SensorSystem" + i;
                if (!unit.doesSectionExist(section))
                    continue;
                string kind = Text(unit, section, "Type"), name = Text(unit, section, "SystemName");
                if (kind.Equals("Radar", StringComparison.OrdinalIgnoreCase))
                {
                    SensorFact radar = Sensor(sensors, section, kind, name);
                    radar.MinAltitudeM = Number(sensors, name, "MinAltitude");
                    radar.MaxAltitudeM = Number(sensors, name, "MaxAltitude");
                    radar.SubClutterDb = Number(sensors, name, "SubClutterVisibility");
                    radar.LookDown = Number(sensors, name, "LookDownMultiplier");
                    sight.Radars.Add(radar);
                }
                else if (kind.Equals("ESM", StringComparison.OrdinalIgnoreCase))
                {
                    SensorFact esm = Sensor(sensors, section, kind, name);
                    esm.AngularResolutionDeg = Number(sensors, name, "AngularResolution");
                    esm.OverHorizon = Number(sensors, name, "OverHorizonMultiplier");
                    sight.Esm.Add(esm);
                }
                else if (kind.Equals("Visual", StringComparison.OrdinalIgnoreCase))
                {
                    string system = name.Length > 0 ? name : section;
                    double vid = Number(unit, section, "VIDRangeMultiplier") ?? Number(sensors, system, "VIDRangeMultiplier") ?? 1;
                    double range = Number(unit, section, "MaxRangeMultiplier") ?? Number(sensors, system, "MaxRangeMultiplier") ?? 1;
                    sight.Optics.Add(new SensorFact
                    {
                        Slot = section, Kind = kind, Name = system, Type = Text(sensors, system, "Type"),
                        VidMultiplier = vid, RangeMultiplier = Math.Max(range, vid),
                        LookDown = Number(unit, section, "LookDownMultiplier") ?? Number(sensors, system, "LookDownMultiplier") ?? 1,
                    });
                }
            }
            sight.RcsM2 = Rcs(unit, 100);
            sight.VidNm = Number(unit, "SensorData", "VisualIdentificationRange") ?? 10;
            sight.MinReturnKw = Number(sensors, "RCS", "MinDetectableReturnPowerRadar") ?? 2e-14;
            return sight;
        }

        // (0.26, auto-resolve step 7b) The game's JamToSignalBurnThroughRatio (sensors.ini [RCS]; RCSValues' 3 when none).
        public static double BurnThroughRatio() => Number(SensorsIni(), "RCS", "JamToSignalBurnThroughRatio") ?? 3;

        // A ship's facts: its sensors, its systems in each of `loadouts` (names as ShipSpec has them: "Default" the default one), named
        // for `weaponsYear`, and its BaseNoise.
        public static RatingFacts Ship(IniHandler unit, IEnumerable<string> loadouts, int weaponsYear)
        {
            var facts = new RatingFacts();
            if (unit == null)
                return facts;
            facts.Sensors = Sensors(unit);
            facts.BaseNoise = Number(unit, "SensorData", "BaseNoise");
            IniHandler weapons = WeaponsIni();
            foreach (string loadout in loadouts.Distinct())
            {
                facts.Systems[loadout] = Systems(unit, weapons, loadout, weaponsYear);
                facts.Launchers[loadout] = Launchers(unit, weapons, loadout, weaponsYear);
            }
            return facts;
        }

        // (0.26, auto-resolve step 6) The launchers a ship or a unit ashore has in a loadout (Core/Data LauncherFact): what each fires, its
        // containers and rails, whether it reloads, its reload time and fire rate, read as the game's loader reads them (the unit section's
        // ReloadTime first, then weapons.ini's; the game's defaults, 10 s and 60 a minute, when neither gives one).
        private static readonly string[] LauncherTypes = { "Missile", "Torpedo", "RBU", "MLRS" };

        private static List<LauncherFact> Launchers(IniHandler unit, IniHandler weapons, string loadout, int weaponsYear)
        {
            var list = new List<LauncherFact>();
            int count = unit.readValue("WeaponSystems", "NumberOfWeaponSystems", 0, performLogging: false);
            string own = loadout == "Default" ? null : loadout;
            for (int j = 1; j <= Math.Max(count, 30); j++)
            {
                string section = WeaponLoad.Section(j, own, unit.doesSectionExist, (s, k) => unit.doesKeyExist(s, k), (s, k) => unit.readValue(s, k, "", performLogging: false));
                if (section == null || !unit.doesSectionExist(section))
                    continue;
                string type = Text(unit, section, "Type");
                if (!LauncherTypes.Any(t => t.Equals(type, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var launcher = new LauncherFact { Type = type, Name = Text(unit, section, "SystemName") };
                string magazine = Text(unit, section, "AssociatedMagazine");
                if (magazine.Length > 0 && unit.doesSectionExist(magazine))
                {
                    launcher.Reloads = true;
                    int types = unit.readValue(magazine, "NumberOfAmmunitionTypes", 1, performLogging: false);
                    for (int i = 1; i <= types; i++)
                    {
                        string ammo = ShipStores.Resolve(unit, Text(unit, magazine, $"Ammunition{i}"), weaponsYear);
                        if (ammo.Length > 0)
                            launcher.Ammo.Add(ammo);
                    }
                }
                string fires = ShipStores.Resolve(unit, Text(unit, section, "Ammunition"), weaponsYear);
                if (fires.Length > 0)
                    launcher.Ammo.Add(fires);
                launcher.Containers = Math.Max(1, (int)(Number(unit, section, "NumberOfContainers") ?? 1));
                launcher.Rails = Math.Max(1, (int)(Number(weapons, launcher.Name, "NumberOfAttachments") ?? 1));
                launcher.Salvo = Math.Max(1, (int)(Number(weapons, launcher.Name, "SalvoFireAmount") ?? 1));
                double? reload = Number(unit, section, "ReloadTime") ?? Number(weapons, launcher.Name, "ReloadTime");
                double? rate = Number(unit, section, "FireRate") ?? Number(weapons, launcher.Name, "FireRate");
                launcher.Defaulted = reload == null && rate == null;
                launcher.ReloadS = reload ?? 10;
                launcher.FireRate = rate ?? 60;
                list.Add(launcher);
            }
            return list;
        }

        private static List<SystemFact> Systems(IniHandler unit, IniHandler weapons, string loadout, int weaponsYear)
        {
            var list = new List<SystemFact>();
            int count = unit.readValue("WeaponSystems", "NumberOfWeaponSystems", 0, performLogging: false);
            string own = loadout == "Default" ? null : loadout;
            for (int j = 1; j <= Math.Max(count, 30); j++)
            {
                string section = WeaponLoad.Section(j, own, unit.doesSectionExist, (s, k) => unit.doesKeyExist(s, k), (s, k) => unit.readValue(s, k, "", performLogging: false));
                if (section == null || !unit.doesSectionExist(section))
                    continue;
                string type = Text(unit, section, "Type");
                if (!SystemTypes.Any(t => t.Equals(type, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var system = new SystemFact { Type = type, Name = Text(unit, section, "SystemName") };
                string magazine = Text(unit, section, "AssociatedMagazine");
                if (magazine.Length > 0 && unit.doesSectionExist(magazine))
                {
                    int types = unit.readValue(magazine, "NumberOfAmmunitionTypes", 1, performLogging: false);
                    for (int i = 1; i <= types; i++)
                    {
                        string ammo = ShipStores.Resolve(unit, Text(unit, magazine, $"Ammunition{i}"), weaponsYear);
                        if (ammo.Length > 0)
                            system.Ammo.Add(ammo);
                    }
                }
                string fires = ShipStores.Resolve(unit, Text(unit, section, "Ammunition"), weaponsYear);
                if (fires.Length > 0)
                    system.Ammo.Add(fires);
                system.Sensors.AddRange(Text(unit, section, "AssociatedSensors").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0));
                if (!type.Equals("Missile", StringComparison.OrdinalIgnoreCase) && system.Name.Length > 0)
                {
                    system.MissileIntercept = Number(weapons, system.Name, "MissileInterceptChance");
                    system.FireRate = Number(weapons, system.Name, "FireRate");
                    system.AircraftIntercept = Number(weapons, system.Name, "AircraftInterceptChance") ?? system.MissileIntercept;
                }
                list.Add(system);
            }
            return list;
        }

        // A weapon's facts, from its ammunition file.
        public static void Weapon(IniHandler ammo, WeaponSpec weapon)
        {
            if (ammo == null)
                return;
            weapon.GuidanceType = (int)(Number(ammo, "Guidance", "GuidanceType") ?? 0);
            weapon.MidCourse = (int)(Number(ammo, "Guidance", "MidCourseCorrection") ?? 0);
            // ((0.26, auto-resolve 10c) A torpedo's guidance at ships and its reliability, as AmmunitionParameters
            // reads them (SeekerReliability and WarheadReliability default 1, WireCountermeasureBonus 0).)
            weapon.VesselGuidanceType = (int)(Number(ammo, "Guidance", "VesselAttackGuidanceType") ?? 0);
            weapon.SeekerReliability = Number(ammo, "Guidance", "SeekerReliability") ?? 1;
            weapon.WarheadReliability = Number(ammo, "Guidance", "WarheadReliability") ?? 1;
            weapon.WireAntiChaff = Number(ammo, "Guidance", "WireCountermeasureBonus") ?? 0;
            weapon.Asroc = Text(ammo, "General", "Type").Equals("ASROC", StringComparison.OrdinalIgnoreCase);
            // ((0.26, auto-resolve step 6) Its weight: a heavyweight torpedo's, WeaponSpec.WeightKg.)
            weapon.WeightKg = Number(ammo, "General", "Mass") ?? 0;
            string sonar = Text(ammo, "OnBoardSystems", "Sonar");
            if (sonar.Length > 0)
                weapon.BuoySonar = Sensor(SensorsIni(), "OnBoardSystems", "Sonar", sonar);
            Countermeasures(ammo, weapon);
        }

        // (0.26, auto-resolve step 7b: countermeasures from the game data) A weapon's figures for the missile defence, as the game's
        // AmmunitionParameters reads them (Core/Data/WeaponSpec has what each is): its ECCM (AntiCountermeasuresBonus, AntiJammerBonus: 1, immune,
        // when the file gives none, the game's default), its evasion (MissileEvasiveness, else CIWSDefenceBonus) and SAM defence bonus
        // (MissileDefenceBonus, one above 1 read as a percentage), home-on-jam (SecondaryPassiveRadarGuidanceType), the height it comes in at
        // (ReferenceTargets.ProfileForMissile's: TerminalAlt above 0, else FinalFlightPhaseAlt (20 ft for Maintain, Target or Launcher, the
        // game's), which defaults to SeaSkimmingAlt and that to MaxLoftAlt; else its MinAttackAltitude, else 15 ft), a SAM's low-altitude
        // limit and penalty (MinAttackAltitude, InterceptOutOfAltitudePenalty, else ammunition/damage.ini's), a chaff round's SpoofChance, and a
        // pod's jammer and chaff.
        private static void Countermeasures(IniHandler ammo, WeaponSpec weapon)
        {
            weapon.AntiChaff = Number(ammo, "Guidance", "AntiCountermeasuresBonus") ?? 1;
            weapon.AntiJam = Number(ammo, "Guidance", "AntiJammerBonus") ?? 1;
            weapon.Evasion = Math.Max(0, Number(ammo, "General", "MissileEvasiveness") ?? Number(ammo, "General", "CIWSDefenceBonus") ?? 0);
            double bonus = Number(ammo, "General", "MissileDefenceBonus") ?? 0;
            weapon.SamDefence = bonus > 1 ? bonus / 100 : bonus;
            string homing = Text(ammo, "Guidance", "SecondaryPassiveRadarGuidanceType");
            weapon.HomeOnJam = homing.Equals("HomeOnJam", StringComparison.OrdinalIgnoreCase) || homing.Equals("Full", StringComparison.OrdinalIgnoreCase);
            double loft = Number(ammo, "Guidance", "MaxLoftAlt") ?? 0;
            double skim = Number(ammo, "Guidance", "SeaSkimmingAlt") ?? loft;
            string final = Text(ammo, "Guidance", "FinalFlightPhaseAlt");
            double finalFt = final.Length == 0 ? skim
                : new[] { "maintain", "target", "launcher" }.Contains(final.ToLowerInvariant()) ? 20 : Number(ammo, "Guidance", "FinalFlightPhaseAlt") ?? skim;
            double terminal = Number(ammo, "Guidance", "TerminalAlt") ?? -1;
            double minAttack = Number(ammo, "Guidance", "MinAttackAltitude") ?? 0;
            weapon.AltitudeFt = terminal > 0 ? terminal : finalFt > 0 ? finalFt : minAttack > 0 ? minAttack : 15;
            weapon.MinAttackFt = Math.Max(0, minAttack);
            double maxAttack = Number(ammo, "Guidance", "MaxAttackAltitude") ?? 0;
            weapon.MaxAttackFt = maxAttack > 0 && maxAttack < 400000 ? maxAttack : 0;
            weapon.AltitudePenalty = Number(ammo, "WarheadData", "InterceptOutOfAltitudePenalty") ?? DamagePenalty();
            // (A SAM's speed limit and penalty; a missile's own jammer, as the game's scorer reads it
            // (PointValueWeaponScorer.MissileSelfJamChance: the best JamChance of its [OnBoardSystems] ECM list; none read, its
            // OnboardJammerSamPkMult 0.7, so 0.3).)
            weapon.TerminalKnots = Number(ammo, "Guidance", "TerminalVelocity") ?? weapon.SpeedKnots;
            double maxKnots = Number(ammo, "Guidance", "MaxAttackVelocity") ?? 0;
            weapon.MaxAttackKnots = maxKnots > 0 && maxKnots < 1e6 ? maxKnots : 0;
            weapon.SpeedPenalty = Number(ammo, "WarheadData", "InterceptSpeedPenaltyMultiplier") ?? DamageSpeedPenalty();
            string[] ecm = Text(ammo, "OnBoardSystems", "ECM").Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            if (ecm.Length > 0)
            {
                double self = ecm.Select(s => Number(SensorsIni(), s, "JamChance") ?? 0).Max();
                weapon.SelfJam = self > 0 ? Math.Min(1, self) : 0.3;
            }
            string type = Text(ammo, "General", "Type");
            if (type.Equals("Chaff", StringComparison.OrdinalIgnoreCase))
                weapon.SpoofChance = Number(ammo, "ECM", "SpoofChance") ?? 0.3;
            if (type.Equals("Container", StringComparison.OrdinalIgnoreCase))
            {
                weapon.Jam = DefensiveJam(Sensors(ammo));
                (weapon.ChaffRounds, weapon.ChaffSpoof) = Chaff(ammo, 0);
            }
        }

        // (0.26, auto-resolve step 7b) The best JamChance of the jammers among `sensors` that jam an attacking weapon (sensors.ini Type
        // Defensive or Universal: ECM.tryToJamAttackingWeapon is a defensive jammer's), the game's 0.15 (EcmRecord) for one that gives none;
        // 0 without any.
        public static double DefensiveJam(IEnumerable<SensorFact> sensors) => Core.Data.Countermeasures.DefensiveJam(sensors);

        // ammunition/damage.ini's InterceptOutOfAltitudePenalty, the game's default for every weapon (0.4 without the file), read once.
        private static double? _damagePenalty;

        private static double DamagePenalty()
        {
            if (_damagePenalty == null)
                _damagePenalty = Number(Utils.openIniFile("/ammunition", "/damage.ini", logErrors: false), "General", "InterceptOutOfAltitudePenalty") ?? 0.4;
            return _damagePenalty.Value;
        }

        // ammunition/damage.ini's InterceptSpeedPenaltyMultiplier (1 without the file, the game's default), read once.
        private static double? _speedPenalty;

        private static double DamageSpeedPenalty()
        {
            if (_speedPenalty == null)
                _speedPenalty = Number(Utils.openIniFile("/ammunition", "/damage.ini", logErrors: false), "General", "InterceptSpeedPenaltyMultiplier") ?? 1;
            return _speedPenalty.Value;
        }

        // (0.26, auto-resolve step 7b) A unit's (or a pod's) chaff, as the game's WeaponSystemChaff loads it: each [WeaponSystemN] of Type Chaff
        // (the section its default loadout reads, WeaponLoad.Section), its magazine's rounds (AssociatedMagazine: Ammunition<i>_Count), else
        // the launcher's own (weapons.ini RoundsLoaded); only rounds whose ammunition is of Type Chaff (not noisemakers), and their best [ECM]
        // SpoofChance (the game's 0.3 when none). (0, 0) without any.
        public static (int Rounds, double Spoof) Chaff(IniHandler unit, int weaponsYear) => Dispensed(unit, weaponsYear, "Chaff");

        // ((0.26, auto-resolve 10c: decoys from the game data) A ship's noisemakers, read as its chaff (Dispensed): each
        // [WeaponSystemN] of Type Noisemaker (a Perry's CSA Mk 2 ejector, its NoisemakerMagazine's 20 ADC Mk 1), rounds of Type Noisemaker,
        // their best [ECM] SpoofChance (ADC Mk 1 and wp_noisemaker 0.7; the game's AmmunitionParameters default 0.3 when none).
        public static (int Rounds, double Spoof) Noisemakers(IniHandler unit, int weaponsYear) => Dispensed(unit, weaponsYear, "Noisemaker");

        // ((0.26, auto-resolve 10c) A ship's towed torpedo decoy, as ObjectBaseLoader.loadDecoySystems reads it: each [DecoySystemN]
        // (NumberOfDecoySystems in [DecoySystems], 1 by default) its Countermeasure, a round of Type Noisemaker; the best [ECM] SpoofChance
        // (AN/SLQ-25 Nixie 0.85; 0.3 when none). 0 without any.
        public static double TowedDecoy(IniHandler unit)
        {
            if (unit == null || !unit.doesSectionExist("DecoySystems"))
                return 0;
            int count = unit.readValue("DecoySystems", "NumberOfDecoySystems", 1, performLogging: false);
            double spoof = 0;
            for (int i = 1; i <= count; i++)
            {
                string ammo = Text(unit, "DecoySystem" + i, "Countermeasure");
                if (ammo.Length == 0)
                    continue;
                IniHandler round = Utils.openIniFile("/ammunition", "/" + ammo + ".ini", logErrors: false);
                if (Text(round, "General", "Type").Equals("Noisemaker", StringComparison.OrdinalIgnoreCase))
                    spoof = Math.Max(spoof, Number(round, "ECM", "SpoofChance") ?? 0.3);
            }
            return spoof;
        }

        private static (int Rounds, double Spoof) Dispensed(IniHandler unit, int weaponsYear, string kind)
        {
            if (unit == null)
                return (0, 0);
            IniHandler weapons = WeaponsIni();
            int count = unit.readValue("WeaponSystems", "NumberOfWeaponSystems", 0, performLogging: false);
            int rounds = 0;
            double spoof = 0;
            for (int j = 1; j <= Math.Max(count, 30); j++)
            {
                string section = WeaponLoad.Section(j, null, unit.doesSectionExist, (s, k) => unit.doesKeyExist(s, k), (s, k) => unit.readValue(s, k, "", performLogging: false));
                if (section == null || !unit.doesSectionExist(section) || !Text(unit, section, "Type").Equals(kind, StringComparison.OrdinalIgnoreCase))
                    continue;
                var load = new List<(string Ammo, int Rounds)>();
                string magazine = Text(unit, section, "AssociatedMagazine");
                if (magazine.Length > 0 && unit.doesSectionExist(magazine))
                {
                    int types = unit.readValue(magazine, "NumberOfAmmunitionTypes", 1, performLogging: false);
                    for (int i = 1; i <= types; i++)
                        load.Add((ShipStores.Resolve(unit, Text(unit, magazine, $"Ammunition{i}"), weaponsYear), (int)(Number(unit, magazine, $"Ammunition{i}_Count") ?? 0)));
                }
                else
                    load.Add((ShipStores.Resolve(unit, Text(unit, section, "Ammunition"), weaponsYear), (int)(Number(weapons, Text(unit, section, "SystemName"), "RoundsLoaded") ?? 1)));
                foreach (var (ammo, n) in load.Where(l => l.Ammo.Length > 0 && l.Rounds > 0))
                {
                    IniHandler round = Utils.openIniFile("/ammunition", "/" + ammo + ".ini", logErrors: false);
                    if (!Text(round, "General", "Type").Equals(kind, StringComparison.OrdinalIgnoreCase))
                        continue;
                    rounds += n;
                    spoof = Math.Max(spoof, Number(round, "ECM", "SpoofChance") ?? 0.3);
                }
            }
            return (rounds, spoof);
        }

        // The game's sensors, merged across mods (as ShipStores' weapons.ini); without the game's call, the one file.
        // Each opened once a catalogue (Forget, with UnitCatalog.Forget: a new session's mods), not for every unit and sonobuoy.
        private static IniHandler _sensors, _weapons;
        private static bool _open;

        private static void Open()
        {
            if (_open)
                return;
            _sensors = GameFacts.Has(GameFacts.MergedWeapons) ? MergedSensors() : Utils.openIniFile("/systems", "/sensors.ini", logErrors: false);
            _weapons = ShipStores.WeaponsIni();
            _open = true;
        }

        public static void Forget()
        {
            _open = false;
            _damagePenalty = _speedPenalty = null;
            _sensors = _weapons = null;
        }

        private static IniHandler SensorsIni()
        {
            Open();
            return _sensors;
        }

        private static IniHandler WeaponsIni()
        {
            Open();
            return _weapons;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IniHandler MergedSensors() => Utils.openVirtualIniFile("systems", "sensors", "sensors");
    }
}
