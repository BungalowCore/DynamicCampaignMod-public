using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicCampaignMod.Core.Data;
using SeaPower;

namespace DynamicCampaignMod.Game.Units
{
    // Where a ship type keeps each ammunition, read from its unit ini as the game's loader reads it (the
    // loadout of the campaign's start year, date-based weapons resolved for the campaign's year now, as the game resolves them
    // for a battle's date: 0.25):
    // - magazines ([WeaponSystemN] AssociatedMagazine=<section>, Ammunition<i> and Ammunition<i>_Count);
    // - rounds on gun and CIWS mounts (weapons.ini RoundsLoaded), counted on top of their magazine;
    // - rounds on launchers without a magazine (NumberOfContainers x weapons.ini NumberOfAttachments).
    // Launchers fed from a magazine hold rounds taken from it, so only the magazine counts.
    // The battle writer uses the slots to put a ship's depleted stores into the mission, per weapon system,
    // as the game's mission editor writes them ([<unit>_<weapon system section>]).
    // (0.23, players: a Coontz showed 2 Harpoons where the game loads 8, another mod shipping its own systems/weapons.ini)
    // weapons.ini is read as the game reads it: systems/weapons.ini and systems/weapons/*.ini of every enabled folder merged
    // key by key (Utils.openVirtualIniFile, the game's cached merge). The one file of the highest folder that had it, read
    // before, let a mod's partial file hide the game's own: every launcher at 1 round a container, every mount at none.
    internal sealed class ShipStores
    {
        // (Its slots: Core/Data/StoreSlot, so that the pools made of them and the mission's keys are tested there.)
        // The loadout the ship sails with (null: the default one; missions name it "Default", and it is read as "Default").
        public string Loadout;
        public readonly List<StoreSlot> Slots = new List<StoreSlot>();
        // ((Custom weapons, CS-rules R1) Every weapon system section of the loadout read, with its SystemName, Type and magazine: what makes
        // its pools, Core/Data/StoreLayout.Pools.)
        public readonly List<StoreSystem> Systems = new List<StoreSystem>();

        // `loadout`: that loadout rather than the one of the year (null). (0.25) `weaponsYear`: the date-based weapons
        // named for that year, the campaign's as it is now (the loadout stays the one of `year`, its start); 0: `year`.
        public static ShipStores Read(IniHandler ini, int year, string loadout = null, int weaponsYear = 0)
        {
            if (weaponsYear <= 0)
                weaponsYear = year;
            var stores = new ShipStores { Loadout = loadout == null ? ChooseLoadout(ini, year) : loadout == "Default" ? null : loadout };
            IniHandler weapons = WeaponsIni();
            if (weapons == null)
                UnitCatalog.WarnOnce("weapons.ini", "No weapons.ini found; assuming 1 round per launcher container and no ready rounds on gun mounts.");
            var magazines = new HashSet<string>();
            int count = ini.readValue("WeaponSystems", "NumberOfWeaponSystems", 0, performLogging: false);
            for (int j = 1; j <= count; j++)
            {
                // (0.23: an Udaloy's SA-N-9 read 0) The game's rule, its default loadout named "Default" too
                // (WeaponLoad.Section): the Udaloy's SA-N-9 are only in [WeaponSystem1Default] and [WeaponSystem2Default].
                string section = WeaponLoad.Section(j, stores.Loadout, ini.doesSectionExist, (s, k) => ini.doesKeyExist(s, k),
                                                    (s, k) => ini.readValue(s, k, "", performLogging: false));
                if (section == null || !ini.doesSectionExist(section))
                    continue;
                string type = ini.readValue(section, "Type", "", performLogging: false).Trim();
                if (type.Length == 0 || type.Equals("Hardpoint", StringComparison.OrdinalIgnoreCase))
                    continue;
                string system = ini.readValue(section, "SystemName", "", performLogging: false).Trim();
                string magazine = ini.readValue(section, "AssociatedMagazine", "", performLogging: false).Trim();
                bool mount = type == "Gun" || type == "CIWS" || type == "Chaff";
                // (Its rails, and whether it reloads from a CampaignMagazine (read from the section the game's loader reads it
                // from, ObjectBaseLoader: that magazine is never counted here, BattleSession.Count leaves it out too).)
                stores.Systems.Add(new StoreSystem
                {
                    Section = section, System = system, Type = type,
                    Magazine = magazine.Length > 0 && ini.doesSectionExist(magazine) ? magazine : null,
                    Rails = mount ? 0 : ini.readValue(section, "NumberOfContainers", 1, performLogging: false) * (weapons?.readValue(system, "NumberOfAttachments", 1, performLogging: false) ?? 1),
                    CampaignMagazine = ini.readValue(section, "CampaignMagazine", "", performLogging: false).Trim().Length > 0
                                       || ini.readValue($"WeaponSystem{j}", "CampaignMagazine", "", performLogging: false).Trim().Length > 0,
                });
                int roundsLoaded = weapons?.readValue(system, "RoundsLoaded", 0, performLogging: false) ?? 0;
                // (0.23, players) A system whose rounds are read from weapons.ini missing there, told once a system: they are
                // guessed, and the battle's own load may differ (BattleSession logs that).
                void Unknown()
                {
                    if (weapons != null && system.Length > 0 && !weapons.doesSectionExist(system))
                        UnitCatalog.WarnOnce("weapons:" + system, mount ? $"weapons.ini has no [{system}]; assuming no ready rounds on its mounts."
                                                                          : $"weapons.ini has no [{system}]; assuming 1 round per container.");
                }

                if (magazine.Length > 0 && ini.doesSectionExist(magazine))
                {
                    if (mount)
                        Unknown();
                    if (magazines.Add(magazine))
                    {
                        int types = ini.readValue(magazine, "NumberOfAmmunitionTypes", 1, performLogging: false);
                        // (Each weapon's place in the game's list of the magazine (WeaponMagazineSystem.LoadFromInI: a weapon
                        // once, in index order, one with no weapon for the year left out, one at 0 rounds kept).)
                        var listed = new List<string>();
                        for (int i = 1; i <= types; i++)
                        {
                            string raw = ini.readValue(magazine, $"Ammunition{i}", "", performLogging: false);
                            string ammo = Resolve(ini, raw, weaponsYear);
                            if (ammo.Length > 0 && !listed.Contains(ammo))
                                listed.Add(ammo);
                            int rounds = ini.readValue(magazine, $"Ammunition{i}_Count", 0, performLogging: false);
                            // ((Custom weapons, CS-rules R1) Its density as the game's stores editor packs a magazine's own entry (its magazine
                            // reference's: Ammunition<i>_Density, 1 when none), and the weapons a date-based one may be.)
                            if (ammo.Length > 0 && rounds > 0)
                                stores.Slots.Add(new StoreSlot
                                {
                                    WeaponSystemSection = section, Place = StorePlace.Magazine, Magazine = magazine, Index = i, Ammo = ammo, Count = rounds,
                                    System = system, Type = type, Dated = Options(ini, raw), ListIndex = listed.IndexOf(ammo) + 1,
                                    Density = Math.Max(1, ini.readValue(magazine, $"Ammunition{i}_Density", 1, performLogging: false)),
                                });
                        }
                    }
                    if (mount && roundsLoaded > 0)
                    {
                        string ammo = Resolve(ini, ini.readValue(magazine, "Ammunition1", "", performLogging: false), weaponsYear);
                        if (ammo.Length > 0)
                            stores.Slots.Add(new StoreSlot { WeaponSystemSection = section, Place = StorePlace.Mount, Magazine = magazine, Ammo = ammo, Count = roundsLoaded,
                                                             System = system, Type = type });
                    }
                }
                else
                {
                    string raw = ini.readValue(section, "Ammunition", "", performLogging: false);
                    string ammo = Resolve(ini, raw, weaponsYear);
                    if (ammo.Length == 0)
                        continue;
                    Unknown();
                    int rounds = mount
                        ? roundsLoaded
                        : ini.readValue(section, "NumberOfContainers", 1, performLogging: false) * (weapons?.readValue(system, "NumberOfAttachments", 1, performLogging: false) ?? 1);
                    if (rounds > 0)
                        stores.Slots.Add(new StoreSlot { WeaponSystemSection = section, Place = mount ? StorePlace.Mount : StorePlace.Launcher, Ammo = ammo, Count = rounds,
                                                         System = system, Type = type, Dated = Options(ini, raw) });
                }
            }
            // ((1.0.1 1972 anachronisms) A weapon the campaign holds back before its year (a 1972 Lütjens' Harpoons): its slots empty.)
            StoreLayout.Withhold(stores.Slots, weaponsYear);
            return stores;
        }

        // The game's weapons, merged across mods; without the game's call (GameFacts.MergedWeapons), the one file, as before 0.23.
        // ((0.26, own ratings) RatingFactsReader's too.)
        internal static IniHandler WeaponsIni() =>
            GameFacts.Has(GameFacts.MergedWeapons) ? Merged() : Utils.openIniFile("/systems", "/weapons.ini", logErrors: false);

        // (In a method of its own: one compiled against a game member an update took away fails at its call, never called then.)
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IniHandler Merged() => Utils.openVirtualIniFile("systems", "weapons", "weapons");

        // Full load by ammunition (a withheld weapon none: 1.0.1 1972 anachronisms).
        public Dictionary<string, int> FullLoad() =>
            Slots.Where(s => !s.Withheld).GroupBy(s => s.Ammo).ToDictionary(g => g.Key, g => g.Sum(s => s.Count));

        // Each slot's count once what the ship no longer has is taken out: from its magazines first (the last
        // slot first), then from launchers and mounts. Ammunition not listed in `aboard` stays full.
        // (Core/Data/StoreLayout.Deplete, tested there.)
        public List<(StoreSlot Slot, int Count)> Deplete(IReadOnlyDictionary<string, int> aboard) => StoreLayout.Deplete(Slots, aboard);

        // The latest of the unit's loadouts in service by `year` (LoadoutDate_<name>; none: always), unless
        // that is the default one.
        // The unit's loadouts (AvailableLoadouts) and the year each came into service (LoadoutDate_<name>, 0: none).
        public static List<(string Name, int Year)> LoadoutsOf(IniHandler ini) =>
            ini.readValue("WeaponSystems", "AvailableLoadouts", "", performLogging: false)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Distinct()
                .Select(name => (name, ini.readValue("WeaponSystems", "LoadoutDate_" + name, 0, performLogging: false))).ToList();

        private static string ChooseLoadout(IniHandler ini, int year)
        {
            string[] loadouts = ini.readValue("WeaponSystems", "AvailableLoadouts", "", performLogging: false)
                .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray();
            string best = null;
            int bestDate = int.MinValue;
            foreach (string name in loadouts)
            {
                int date = ini.readValue("WeaponSystems", "LoadoutDate_" + name, 0, performLogging: false);
                if (date <= year && date > bestDate)
                {
                    best = name;
                    bestDate = date;
                }
            }
            return best == null || best == "Default" ? null : best;
        }

        // DateBased_<x>: the weapon of [WeaponSystems] DateBased_<x>=<year>,<ammo>|... in service by `year`
        // (the earliest if none yet), as the game resolves it with the battle's date.
        public static string Resolve(IniHandler ini, string ammo, int year)
        {
            ammo = (ammo ?? "").Trim();
            if (!ammo.StartsWith("DateBased_"))
                return ammo;
            var options = Dates(ini, ammo);
            if (options.Count == 0)
                return "";
            string resolved = options.LastOrDefault(o => o.Year <= year).Ammo ?? options[0].Ammo;
            // (0.25: "None" for a year is no weapon, as the game reads it: Utils.IsNoneAmmo.)
            return resolved.Equals("None", StringComparison.OrdinalIgnoreCase) ? "" : resolved;
        }

        private static List<(int Year, string Ammo)> Dates(IniHandler ini, string ammo) =>
            ini.readValue("WeaponSystems", ammo, "", performLogging: false).Split('|')
                .Select(o => o.Split(','))
                .Where(p => p.Length >= 2 && int.TryParse(p[0].Trim(), out _))
                .Select(p => (Year: int.Parse(p[0].Trim()), Ammo: p[1].Trim()))
                .OrderBy(p => p.Year)
                .ToList();

        // ((Custom weapons, CS-rules R2: every date-based alternative of a standard weapon priced) The weapons a DateBased_ entry may be, any
        // year ("None" left out); null for a weapon named outright.
        public static List<string> Options(IniHandler ini, string ammo)
        {
            ammo = (ammo ?? "").Trim();
            if (!ammo.StartsWith("DateBased_"))
                return null;
            return Dates(ini, ammo).Select(o => o.Ammo).Where(a => a.Length > 0 && !a.Equals("None", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
        }
    }
}
