using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicCampaignMod.Core.Data
{
    // ((1.0.1 1972 anachronisms: a few ships and planes in 1972 campaigns had Harpoons) The weapons the campaign
    // holds back before their year of service, whatever the unit's file loads: a ship's slot of one is empty (StoreLayout.Withhold: written 0 in
    // every mission, not in her full load nor her pools), an aircraft's loadout with one is not in service (LoadoutSpec.Year), and the stores
    // editor never offers one. The game's own weapon dates (IOCDate) are not used for this: they would also strip the SA-N-4 off a 1972 Krivak and
    // much else the campaigns are balanced with. A small table instead, by the weapon file's name: every Harpoon (RGM-84, UGM-84, AGM-84; the
    // A model's year, 1977, for all of them).
    // ((1.0.3: the P-3's Harpoons in 1972, and the other aircraft's loadouts looked at too)
    // And the other weapons an aircraft of a 1972 campaign's lists, forces, carrier wings or ships' wings carries in a loadout
    // the game dates in service by 1972 (or not at all) though the weapon came later; each with its real year (Wikipedia),
    // where the game's own is wrong too. Reviewed and left in service, the game's date being wrong or the weapon standing in for its period
    // model (tests/Core.Tests/AircraftEraTests.Period): the AGM-78 Standard ARM (1968), the GBU-10 and GBU-12 Paveway (1968, 1972), the Walleye II
    // (over Vietnam in April 1972), the AIM-9J and AIM-9H (1972), the R-98M for the R-98 (1965), the AIM-7E-4 for the E-2 (1969; the F-15A's, the
    // Fleet Admiral reward), the Kh-26 for the KSR-5 (1969), the Hydra 70 for the 2.75 in FFAR, the Pave Spike pod for Pave Knife.
    // ((Of the weapons this took out, allowed in 1972 anyway: AGM-65B Maverick on the F-4E AntiArmor,
    // BL755 on the Harrier GR.1 SEAD/CAS, R-60 on Su-15, MiG-27 and the Soviet MiG-21, Kh-23 on MiG-27 StrikePrecision, S-25 rockets on
    // MiG-27 and Su-24A AntiArmor; out: Kh-25MP, Kh-29, Kh-58, S-8 (and Harpoon, Skipper, Sidearm, AIM-9L as before; HARM dated 1985).
    // So those five are dated 1972 below, their real years kept in the comments.)
    internal static class WeaponDates
    {
        // (First match wins: a model before its family.) `Loadout`: the table's year is its loadouts' year even where the game dates them later
        // (their LoadoutDate being that weapon's): the HARM's.
        private static readonly (string Prefix, int Year, bool Loadout)[] Table =
        {
            ("usn_rgm-84", 1977, false),
            ("usn_ugm-84", 1977, false),
            ("usn_agm-84", 1977, false),
            // (1.0.3) AIM-9L Sidewinder, "in full production in 1977"; AIM-7F Sparrow, "entered service in 1976" (the game: 1978, 1976).
            ("usn_aim-9l", 1977, false),
            ("usn_aim-7f", 1976, false),
            // (1.0.3) The AGM-65B Maverick (delivered "during the late 1970s"; the game: 1975), standing in for the AGM-65A,
            // operational 30 August 1972: the F-4E's AntiArmor.
            ("usn_agm-65b", 1972, false),
            // (1.0.3) BL755 cluster bomb ("entered service with the Royal Air Force in 1973"): the Harrier GR.1's SEAD and CAS.
            ("raf_bl755", 1972, false),
            // (1.0.3) R-60MK (wp_aa-8; the R-60M "introduced around 1982", the R-60 in series production from 1973): the
            // Su-15's and MiG-27's (and in battle a Soviet MiG-21's, from its unit file's Soviet sections).
            ("wp_aa-8", 1972, false),
            // (1.0.3) Kh-23M (wp_as-7; the Kh-23 "entered service in 1973", the Kh-23M 1974): the MiG-27's StrikePrecision.
            ("wp_as-7", 1972, false),
            // (1.0.3) S-25 rockets ("first entered service with the Soviet Air Force in 1975"): the MiG-27's and Su-24A's AntiArmor.
            ("wp_s-25", 1972, false),
            // (1.0.3) Kh-25MP (wp_as-12): the Kh-25M family was completed by the end of 1978 (the game gives no date). The MiG-27's SEAD, SEADLongRange.
            ("wp_as-12", 1979, false),
            // (1.0.3) Kh-29 (wp_as-14a, wp_as-14b): "entered service with the Soviet Air Force in 1980". The MiG-27's and Su-24A's AntiShip.
            ("wp_as-14", 1980, false),
            // (1.0.3) Kh-58 (wp_as-11): "deployed in 1982 on the Su-24M". The Su-24A's SEAD.
            ("wp_as-11", 1982, false),
            // (1.0.3) S-8 rockets: "entered service in 1984". The MiG-27's and Su-24A's CAS.
            ("wp_s-8", 1984, false),
            // (1.0.3) AGM-88 HARM in service 1985 (the game: IOC 1983, FOC 1986), its loadouts too: the A-7E's
            // and EA-6B's SEADAdvanced, which the game dates 1988 and 1986, are flown in the 1985 campaigns.
            ("usn_agm-88", 1985, true),
            // (1.0.3: Sidearm out) AGM-122 Sidearm, 1986 (the game's AV-8A and AH-1T SEADAdvanced too).
            ("usn_agm-122", 1986, false),
        };

        private static (int Year, bool Loadout) Entry(string ammo)
        {
            if (!string.IsNullOrEmpty(ammo))
                foreach (var (prefix, year, loadout) in Table)
                    if (ammo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        return (year, loadout);
            return (0, false);
        }

        // The first year the campaign lets `ammo` be carried; 0 when the table doesn't name it (always).
        public static int FirstYear(string ammo) => Entry(ammo).Year;

        // ((1.0.3) A loadout's year from the game's (`gameYear`, its LoadoutDate) and its weapons: the later of the two; where one of its
        // weapons' entries sets its loadouts' year (the HARM's), the table's alone. Before the campaign's "loadoutDates".)
        public static int LoadoutYear(int gameYear, IEnumerable<string> weapons)
        {
            var entries = (weapons ?? Enumerable.Empty<string>()).Select(Entry).ToList();
            int table = entries.Select(e => e.Year).DefaultIfEmpty(0).Max();
            return entries.Any(e => e.Loadout) ? table : Math.Max(gameYear, table);
        }

        // Whether `ammo` may be carried in `year` (no year, 0: yes).
        public static bool InService(string ammo, int year) => year <= 0 || FirstYear(ammo) <= year;

        // The first year all of `weapons` may be carried (0: any).
        public static int FirstYear(IEnumerable<string> weapons) => weapons?.Select(FirstYear).DefaultIfEmpty(0).Max() ?? 0;

        // ((1.0.3) The loadouts a campaign offers of a type in `year`, as the unit catalogue gives them to every path (AIR OPS,
        // the alert lines, missions, the commanders' and the game master's picks, base strikes, the fields' and carriers' stocks and magazines,
        // auto-resolve's weapons, a battle's decks: Game/Units/UnitCatalog). Before, a loadout not in service stayed in the list with its year,
        // and only the paths that asked (LoadoutsIn) left it out: a 1972 field's stock and battle magazine held Harpoons for its P-3Cs' AntiShip,
        // so the game's AI and the battle commander could arm them there, and auto-resolve armed a 1972 A-6E with its AntiShip's Harpoons.
        // Now: those in service then (LoadoutSpec.Year: the game's LoadoutDate, the table's weapons, the campaign's "loadoutDates"), in the
        // file's order; the others go to `later` (AircraftSpec.LaterLoadouts: told apart from a name the type never had; a battle's deck refuses
        // them). Each comes with its year without the table (`Unheld`: the game's date, or the campaign's). A type the table would leave with no
        // armed loadout in service, though its own dates give it one, keeps those at that year: it still flies what it could. Not one, as yet.
        public static List<LoadoutSpec> Offered(IEnumerable<(LoadoutSpec Loadout, int Unheld)> read, int year, out List<LoadoutSpec> later)
        {
            var all = (read ?? Enumerable.Empty<(LoadoutSpec, int)>()).Where(r => r.Loadout != null).ToList();
            bool Armed(LoadoutSpec l) => l.Weapons.Values.Any(n => n > 0);
            if (!all.Any(r => r.Loadout.InService(year) && Armed(r.Loadout)))
                foreach (var (loadout, unheld) in all.Where(r => Armed(r.Loadout) && r.Unheld <= year))
                    loadout.Year = unheld;
            later = all.Where(r => !r.Loadout.InService(year)).Select(r => r.Loadout).ToList();
            return all.Where(r => r.Loadout.InService(year)).Select(r => r.Loadout).ToList();
        }
    }
}
