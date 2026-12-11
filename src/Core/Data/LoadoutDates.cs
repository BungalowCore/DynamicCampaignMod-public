using System.Collections.Generic;

namespace DynamicCampaignMod.Core.Data
{
    // ((1.0.1 package 7: CALCM allowed) A campaign's own year of service for an aircraft's loadout, in place of the
    // game's LoadoutDate_<name>: campaign.json "loadoutDates" { "<aircraft ini>": { "<loadout>": <year> } }. The B-52G's LandAttack (the
    // AGM-86C CALCM, LoadoutDate 1986) is flown in the 1985 campaigns by it. Applied where the unit catalogue reads an aircraft's loadouts
    // (Game/Units/UnitCatalog), after WeaponDates' hold-backs, so AIR OPS, every automatic choice, the battle magazine and prices follow;
    // in battle the game's own loadout gets the same year so its deck panel lists it too (Game/Battle/LoadoutYears).
    internal static class LoadoutDates
    {
        // The year `loadout` of `unitIni` comes into service in this campaign: its override, else `year` as read.
        public static int YearOf(Dictionary<string, Dictionary<string, int>> dates, string unitIni, string loadout, int year)
        {
            if (dates == null || unitIni == null || loadout == null)
                return year;
            return dates.TryGetValue(unitIni, out var byLoadout) && byLoadout != null && byLoadout.TryGetValue(loadout, out int set) ? set : year;
        }

        // Every override of `unitIni` applied to its loadouts.
        public static void Apply(Dictionary<string, Dictionary<string, int>> dates, string unitIni, IEnumerable<LoadoutSpec> loadouts)
        {
            if (dates == null || loadouts == null)
                return;
            foreach (LoadoutSpec loadout in loadouts)
                loadout.Year = YearOf(dates, unitIni, loadout.Name, loadout.Year);
        }
    }
}
