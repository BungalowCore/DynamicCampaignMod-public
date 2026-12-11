using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

namespace DynamicCampaignMod.Core.AI
{
    internal enum AirRole
    {
        Other,
        AirSuperiority,
        Strike,
        AntiShip,
        Sead,
        Asw,
        Recon,
        Support,
    }

    // What a loadout is for, from the game's loadout names (AvailableLoadouts in the aircraft files):
    // AirToAir*, Gun -> air superiority (CAP, intercept); AntiShip* -> anti-ship strike; Strike*, CAS,
    // AntiArmor, LandAttack -> strike; SEAD* -> SEAD; ASW* -> ASW patrol; Recon -> reconnaissance;
    // AEW, EW, Tanker -> support; Ferry, Transport, Passengers, Empty -> other. The player picks loadouts
    // freely; the AI picks the loadout for the mission it wants, and (0.22.1) only one armed for it (For: the name's role and
    // the weapons it needs, Armed), as do the battles' airfield sorties for both sides.
    internal static class AirRoles
    {
        public static AirRole Of(string loadoutName)
        {
            string name = (loadoutName ?? "").Trim();
            bool Starts(string prefix) => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
            if (Starts("AirToAir") || Starts("Gun"))
                return AirRole.AirSuperiority;
            if (Starts("AntiShip"))
                return AirRole.AntiShip;
            if (Starts("SEAD"))
                return AirRole.Sead;
            if (Starts("ASW"))
                return AirRole.Asw;
            if (Starts("Recon"))
                return AirRole.Recon;
            if (Starts("Strike") || Starts("CAS") || Starts("AntiArmor") || Starts("LandAttack"))
                return AirRole.Strike;
            if (Starts("AEW") || Starts("EW") || Starts("Tanker"))
                return AirRole.Support;
            return AirRole.Other;
        }

        // ((0.26, auto-resolve 10c) The long-range intercept fit of an air-superiority loadout, by the game's name
        // "AirToAirIntercept*": an F-14A's 4 AIM-54A, an F-4J's 6 Sparrows, a MiG-25PD's 4 AA-6; what a carrier wing's fighters fly against
        // a bomber raid in auto-resolve (WeaponExchange.AirWingLoadout).)
        public static bool Intercept(string loadoutName) =>
            (loadoutName ?? "").Trim().StartsWith("AirToAirIntercept", StringComparison.OrdinalIgnoreCase);

        // Whether a loadout carries what the role needs, beyond its name (0.22.1, players: "Su-24 bombers were only attacking
        // convoys with guns", "they didn't have any loadout on the hardpoints"). A Su-24M's, MiG-27's or Su-24A's "Gun" loadout
        // is named for air superiority but holds nothing (its pylons hidden), so the AI flew them as fighters. Air superiority
        // needs an air-to-air missile; anti-ship a weapon that hits ships, not a gun; strike one that hits targets ashore or
        // ships, not a gun (a SEAD loadout the same: its anti-radar missiles are ASuW); ASW a torpedo, an ASW weapon or sonobuoys.
        // Reconnaissance, support and the rest need nothing.
        public static bool Armed(LoadoutSpec loadout, AirRole role, IUnitCatalog catalog)
        {
            if (loadout == null)
                return false;
            var weapons = loadout.Weapons.Where(w => w.Value > 0).Select(w => catalog.Weapon(w.Key)).Where(w => w != null);
            bool NotGun(WeaponSpec w) => w.Category != AmmoCategory.Gun;
            switch (role)
            {
                case AirRole.AirSuperiority:
                    return weapons.Any(w => w.Aaw && w.Missile);
                case AirRole.AntiShip:
                    return weapons.Any(w => w.Asuw && NotGun(w));
                case AirRole.Strike:
                case AirRole.Sead:
                    return weapons.Any(w => (w.Land || w.Asuw) && NotGun(w));
                case AirRole.Asw:
                    return weapons.Any(w => w.Category == AmmoCategory.Torpedo || w.Category == AmmoCategory.AntiSubmarine || w.Category == AmmoCategory.Sonobuoy);
                default:
                    return true;
            }
        }

        // A loadout of the role that carries what the role needs (Armed).
        public static bool For(LoadoutSpec loadout, AirRole role, IUnitCatalog catalog) =>
            loadout != null && Of(loadout.Name) == role && Armed(loadout, role, catalog);

        // ((1.0.1 d2-loadouts) The loadout a mission of `role` flies among `loadouts` (For it, and `fits`): an anti-ship one the
        // longest-reaching (AntiShipReachNm; the file's order between equals), any other the first in the file's order, as before.
        public static LoadoutSpec Pick(IEnumerable<LoadoutSpec> loadouts, AirRole role, IUnitCatalog catalog, Func<LoadoutSpec, bool> fits = null)
        {
            IEnumerable<LoadoutSpec> able = loadouts.Where(l => For(l, role, catalog) && (fits == null || fits(l)));
            return role == AirRole.AntiShip ? able.OrderByDescending(l => AntiShipReachNm(l, catalog)).FirstOrDefault() : able.FirstOrDefault();
        }

        // How far a loadout's anti-ship weapons reach: its longest that hits ships and is no gun (0: none).
        public static double AntiShipReachNm(LoadoutSpec loadout, IUnitCatalog catalog) =>
            loadout.Weapons.Where(w => w.Value > 0).Select(w => catalog.Weapon(w.Key)).Where(w => w != null && w.Asuw && w.Category != AmmoCategory.Gun)
                .Select(w => w.RangeNm).DefaultIfEmpty(0).Max();
    }
}
