using System;
using System.Collections.Generic;
using System.Linq;
using DynamicCampaignMod.Core.Data;

// (1.0.1 1972 anachronisms: a few ships and planes in 1972 campaigns had Harpoons) No Harpoon before 1977 (Data/WeaponDates): a
// ship's slot of one is withheld (Data/StoreLayout.Withhold: no rounds, in no pool, written at 0 in every mission), an aircraft's loadout with one waits
// for its year. The layout below is a Lütjens' as its unit file has it (fgs_ddg_lutjens.ini: a Mk 13 magazine of 34 RIM-66B and 6 RGM-84A, an ASROC
// launcher with its magazine), with, for these tests, a Mk 141 canister launcher of 4 RGM-84A (a later Knox's) and an RIM-66B-only magazine.
internal static class WeaponDatesTests
{
    private static StoreSlot Slot(string section, StorePlace place, string ammo, int count, string system, string magazine = null, int index = 0) =>
        new StoreSlot { WeaponSystemSection = section, Place = place, Ammo = ammo, Count = count, System = system, Type = "Missile", Magazine = magazine, Index = index };

    private static List<StoreSystem> Systems() => new List<StoreSystem>
    {
        new StoreSystem { Section = "WeaponSystem1", System = "MK13", Type = "Missile", Magazine = "WeaponMagazineMK13" },
        new StoreSystem { Section = "WeaponSystem2", System = "MK16", Type = "Missile", Magazine = "WeaponMagazineASROC" },
        new StoreSystem { Section = "WeaponSystem3", System = "MK141", Type = "Missile" },
    };

    private static List<StoreSlot> Slots() => new List<StoreSlot>
    {
        Slot("WeaponSystem1", StorePlace.Magazine, "usn_rim-66b", 34, "MK13", "WeaponMagazineMK13", 1),
        Slot("WeaponSystem1", StorePlace.Magazine, "usn_rgm-84a", 6, "MK13", "WeaponMagazineMK13", 2),
        Slot("WeaponSystem2", StorePlace.Magazine, "usn_rur-5", 16, "MK16", "WeaponMagazineASROC", 1),
        Slot("WeaponSystem3", StorePlace.Launcher, "usn_rgm-84a", 4, "MK141"),
    };

    private static PoolRules Rules() => new PoolRules
    {
        Allowed = (system, carried) => carried,
        Value = ammo => 1,
    };

    private static string Keys(IEnumerable<(string Section, string Key, string Value)> keys) =>
        string.Join("\n", keys.GroupBy(k => k.Section).Select(g => $"[{g.Key}] " + string.Join(" ", g.Select(k => $"{k.Key}={k.Value}"))));

    // Every Harpoon from 1977, whichever model; nothing else is held back.
    public static void EveryHarpoonFrom1977AndNothingElse()
    {
        foreach (string harpoon in new[] { "usn_rgm-84a", "usn_rgm-84c", "usn_rgm-84d", "usn_ugm-84a", "usn_ugm-84b", "usn_ugm-84c", "usn_agm-84a", "usn_agm-84c", "usn_agm-84d" })
            Assert.True(WeaponDates.FirstYear(harpoon) == 1977 && !WeaponDates.InService(harpoon, 1972) && !WeaponDates.InService(harpoon, 1976)
                        && WeaponDates.InService(harpoon, 1977) && WeaponDates.InService(harpoon, 1985), harpoon);
        foreach (string other in new[] { "usn_rim-66b", "usn_rim-2f", "usn_rim-24b", "usn_rur-5", "usn_mk-84", "wp_sa-n-4", "usn_agm-12", "", null })
            Assert.True(WeaponDates.FirstYear(other) == 0 && WeaponDates.InService(other, 1972), other ?? "null");
        Assert.True(WeaponDates.InService("usn_rgm-84a", 0), "no year: always");
        Assert.True(WeaponDates.FirstYear(new[] { "usn_mk-82", "usn_agm-84a" }) == 1977 && WeaponDates.FirstYear(new[] { "usn_mk-82" }) == 0
                    && WeaponDates.FirstYear(new string[0]) == 0, "a loadout's year: its latest held-back weapon's");
    }

    // In 1972 a Lütjens' Harpoons are withheld: no rounds, not in her Mk 13's pool (neither a standard weapon nor cells), and every mission writes their
    // slots at 0 (the unit file would load them): a magazine's by index, a launcher's by name. Her RIM-66B and ASROC as before.
    public static void A1972LutjensCarriesNoHarpoon()
    {
        List<StoreSlot> slots = Slots();
        StoreLayout.Withhold(slots, 1972);
        Assert.True(slots.Where(s => s.Ammo == "usn_rgm-84a").All(s => s.Withheld && s.Count == 0), "her Harpoons withheld, no rounds");
        Assert.True(slots.Where(s => s.Ammo != "usn_rgm-84a").All(s => !s.Withheld) && slots[0].Count == 34 && slots[2].Count == 16, "the rest as the file has it");

        List<StorePool> pools = StoreLayout.Pools(Systems(), slots, Rules());
        StorePool mk13 = pools.Single(p => p.Id == "WeaponMagazineMK13");
        Assert.True(mk13.Standard.Count == 1 && mk13.Standard[0] == ("usn_rim-66b", 34) && mk13.Cells == 34, "the Mk 13's pool: her 34 RIM-66B only");
        Assert.True(!pools.Any(p => p.Weapons().Contains("usn_rgm-84a")), "no pool holds or carries a Harpoon (so the stores editor offers none)");

        // No fit, full: only the withheld slots are written, at 0.
        string full = Keys(StoreLayout.Depleted(slots, new Dictionary<string, int> { ["usn_rim-66b"] = 34, ["usn_rur-5"] = 16 }));
        Assert.True(full == "[WeaponSystem1] Ammunition2_Count=0\n[WeaponSystem3] LoadedAmmunitions=usn_rgm-84a,0", full);
        // An older save's 6 Harpoons still in her stock change nothing.
        string old = Keys(StoreLayout.Depleted(slots, new Dictionary<string, int> { ["usn_rim-66b"] = 30, ["usn_rgm-84a"] = 6 }));
        Assert.True(old == "[WeaponSystem1] Ammunition1_Count=30 Ammunition2_Count=0\n[WeaponSystem3] LoadedAmmunitions=usn_rgm-84a,0", old);

        // A fit made before (Harpoons in her Mk 13) loads none: the slot at 0, no Harpoon named.
        var fit = new ShipFit();
        fit.Pools["WeaponMagazineMK13"] = new Dictionary<string, int> { ["usn_rim-66b"] = 30, ["usn_rgm-84a"] = 4 };
        string fitted = Keys(StoreLayout.FitKeys(slots, pools, fit, null));
        Assert.True(fitted == "[WeaponSystem3] LoadedAmmunitions=usn_rgm-84a,0\n[WeaponSystem1] NumberOfAmmunitionTypes=2 Ammunition1_Count=30 Ammunition2_Count=0\n"
                    + "[WeaponSystem2] NumberOfAmmunitionTypes=1 Ammunition1_Count=16", fitted);
    }

    // A fit naming a Harpoon in a pool made for 1972 never gives it (Fits.Contents, so FullLoad, Value, the ratings and the port's rearm):
    // the fit itself untouched, its other weapons as they are; a pool made for 1977, or with no year (the tests' own), gives it.
    public static void A1972PoolsContentsNeverHoldAHarpoon()
    {
        var fit = new ShipFit();
        fit.Pools["WeaponMagazineMK13"] = new Dictionary<string, int> { ["usn_rim-66b"] = 30, ["usn_rgm-84a"] = 4 };
        List<StorePool> pools = StoreLayout.Pools(Systems(), Slots(), new PoolRules { Allowed = (system, carried) => carried, Value = ammo => 1, Year = 1972 });
        StorePool mk13 = pools.Single(p => p.Id == "WeaponMagazineMK13");
        Dictionary<string, int> contents = DynamicCampaignMod.Core.Sim.Fits.Contents(mk13, fit);
        Assert.True(mk13.Year == 1972 && contents.Count == 1 && contents["usn_rim-66b"] == 30 && fit.Pools["WeaponMagazineMK13"].Count == 2, "1972: SM-1 only, the fit untouched");
        mk13.Year = 1977;
        Assert.True(DynamicCampaignMod.Core.Sim.Fits.Contents(mk13, fit).Count == 2, "1977: both");
        mk13.Year = 0;
        Assert.True(ReferenceEquals(DynamicCampaignMod.Core.Sim.Fits.Contents(mk13, fit), fit.Pools["WeaponMagazineMK13"]), "no year: the fit's own");
    }

    // A withheld magazine slot is written by its place in the game's list (GameIndex: an entry before it with no weapon for the year left
    // out of the list), as a fit writes it; the others by their index, as before.
    public static void AWithheldSlotIsWrittenByItsPlaceInTheGamesList()
    {
        var slots = new List<StoreSlot>
        {
            Slot("WeaponSystem1", StorePlace.Magazine, "usn_rim-66b", 34, "MK13", "WeaponMagazineMK13", 1),
            Slot("WeaponSystem1", StorePlace.Magazine, "usn_rgm-84a", 6, "MK13", "WeaponMagazineMK13", 3),
        };
        slots[0].ListIndex = 1;
        slots[1].ListIndex = 2;
        StoreLayout.Withhold(slots, 1972);
        string keys = Keys(StoreLayout.Depleted(slots, new Dictionary<string, int> { ["usn_rim-66b"] = 30 }));
        Assert.True(keys == "[WeaponSystem1] Ammunition1_Count=30 Ammunition2_Count=0", keys);
    }

    // From 1977 nothing is withheld: her Harpoons are hers, written as before (nothing for a full ship).
    public static void From1977HerHarpoonsAreBack()
    {
        List<StoreSlot> slots = Slots();
        StoreLayout.Withhold(slots, 1977);
        Assert.True(slots.All(s => !s.Withheld) && slots[1].Count == 6 && slots[3].Count == 4, "nothing withheld");
        Assert.True(StoreLayout.Pools(Systems(), slots, Rules()).Single(p => p.Id == "WeaponMagazineMK13").Cells == 40, "her Mk 13 of 40 again");
        Assert.True(!StoreLayout.Depleted(slots, new Dictionary<string, int> { ["usn_rim-66b"] = 34, ["usn_rgm-84a"] = 10, ["usn_rur-5"] = 16 }).Any(), "a full ship: no key");
    }
}
