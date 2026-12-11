using System;
using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Data
{
    // The game's rules for a ship's weapon systems and the rounds on them, ported here so the Game layer's reads (ShipStores,
    // BattleSession's count of rounds aboard, the mission's depleted mounts) are tested. (0.23, seen in 0.23.0: an
    // Udaloy's SA-N-9 read 0 rounds, the 30 mm of its AK-630s twice the campaign's in battle.)
    internal static class WeaponLoad
    {
        // The section WeaponSystem<n> is read from in `loadout`, as the game's loader picks it (ObjectBaseLoader.LoadWeaponSystems):
        // the loadout is always named, "Default" included (null here); WeaponSystem<n><loadout> when that section has a SystemName;
        // one without a SystemName drops the system, unless WeaponSystem<n> is a hardpoint. Null: the system is dropped.
        public static string Section(int n, string loadout, Func<string, bool> hasSection, Func<string, string, bool> hasKey, Func<string, string, string> read)
        {
            string section = "WeaponSystem" + n;
            string own = section + (string.IsNullOrEmpty(loadout) ? "Default" : loadout);
            if (!hasSection(own))
                return section;
            if (hasKey(own, "SystemName"))
                return own;
            return string.Equals((read(section, "Type") ?? "").Trim(), "Hardpoint", StringComparison.OrdinalIgnoreCase) ? section : null;
        }

        // ((Game 0.9 port) The loadout a class sails with where the campaign names one (campaign.json
        // "loadouts", CampaignDefinition.loadouts), for a class whose loadouts the game gives no dates: the year can't choose among them
        // (the Valiant's Default is her fit of 1980, her Early the one of 1972). The named loadout when the class has it ("Default": the
        // game's default one, which every class has); null: none named, or one the class hasn't got, and the class sails with the loadout
        // of the year as before (ShipStores.ChooseLoadout).
        public static string StartLoadout(IReadOnlyDictionary<string, string> named, string unitIni, IEnumerable<string> available)
        {
            if (named == null || unitIni == null || !named.TryGetValue(unitIni, out string loadout) || string.IsNullOrWhiteSpace(loadout))
                return null;
            loadout = loadout.Trim();
            if (loadout == "Default")
                return loadout;
            foreach (string name in available ?? Array.Empty<string>())
                if (name == loadout)
                    return loadout;
            return null;
        }

        // One weapon's rounds added to `count`, by ammunition: those loaded, and its own (`ownAmmo`, its internal count) unless
        // the loaded ones already hold that ammunition. A gun or CIWS mount without a magazine copies its own rounds into its
        // loaded ones when it is set up, and fires from those (WeaponSystemGun/CIWS.init); the game's own tally adds both.
        public static void AddWeapon(Dictionary<string, int> count, string ownAmmo, int ownRounds, IEnumerable<KeyValuePair<string, int>> loaded)
        {
            void Add(string ammo, int n) => count[ammo] = (count.TryGetValue(ammo, out int had) ? had : 0) + n;
            bool ownLoaded = false;
            foreach (KeyValuePair<string, int> entry in loaded)
            {
                Add(entry.Key, entry.Value);
                ownLoaded |= entry.Key == ownAmmo;
            }
            if (!string.IsNullOrEmpty(ownAmmo) && !ownLoaded)
                Add(ownAmmo, ownRounds);
        }

        // The keys of a mount's weapon system section that put its ready rounds below full in a mission. The game sets a ship's
        // mounts up before it reads the mission's stores, so one without a magazine has already copied its full rounds into its
        // loaded ones: InternalAmmoCount alone left it full in the battle. Its loaded rounds are written too, as the game's own
        // saves write them (WeaponSystem.SaveStateToFile).
        public static IEnumerable<(string Key, string Value)> MountKeys(string ammo, int rounds, bool fromMagazine)
        {
            string n = rounds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            yield return ("InternalAmmoCount", n);
            if (!fromMagazine)
                yield return ("LoadedAmmunitions", $"{ammo},{n}");
        }
    }
}
